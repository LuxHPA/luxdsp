// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;
using System.Net;
using System.Text.Json;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Control;

/// <summary>
/// The HTTP requests of a control to its music server, each run with its failures as <see cref="ControlException"/>.
/// The server refuses the credentials with a failure of status 401, which a client raises itself for a server that
/// tells it in the body of the answer.
/// </summary>
public class ServerCalls
{
    #region Fields

    /// <summary>
    /// The name of the music server in the messages
    /// </summary>
    private readonly string _server;

    /// <summary>
    /// The state of the connection of the control, which tells a request the server did not answer from a server out of
    /// reach
    /// </summary>
    private readonly Watch<ControlState> _state;

    #endregion

    #region Constructor

    /// <summary>
    /// Runs the requests to <paramref name="server"/> while the control is in <paramref name="state"/>
    /// </summary>
    /// <param name="server">The name of the music server in the messages</param>
    /// <param name="state">The state of the connection of the control</param>
    public ServerCalls(string server, Watch<ControlState> state)
    {
        this._server = server;
        this._state = state;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Runs a request, its failures as <see cref="ControlException"/>
    /// </summary>
    /// <param name="call">The request</param>
    /// <param name="cancellationToken">Stops the request</param>
    public async Task CallAsync(Func<CancellationToken, Task> call, CancellationToken cancellationToken)
    {
        await this.CallAsync(
            async token =>
            {
                await call(token);
                return true;
            },
            cancellationToken);
    }

    /// <summary>
    /// Runs a request that answers, its failures as <see cref="ControlException"/>: refused credentials and a request
    /// not answered while the control is not connected make the server unavailable, any other failure of the request a
    /// failed request
    /// </summary>
    /// <typeparam name="T">The type of the answer</typeparam>
    /// <param name="call">The request</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The answer</returns>
    public async Task<T> CallAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call(cancellationToken);
        }
        catch (Exception error)
        {
            HttpRequestException? httpError = error as HttpRequestException;
            if (httpError is not null && httpError.StatusCode == HttpStatusCode.Unauthorized)
                throw new ControlException(
                    ControlErrorKind.Unavailable, $"{this._server} refused the credentials", error);

            // A connection lost or timed out while the control is not connected is a server out of reach
            bool notAnswered = httpError is { StatusCode: null } || error is TaskCanceledException;
            if (notAnswered && !cancellationToken.IsCancellationRequested
                && this._state.Current.Value != ControlState.Connected)
                throw new ControlException(ControlErrorKind.Unavailable, $"{this._server} cannot be reached", error);

            if (httpError is not null || error is IOException || error is InvalidDataException || error is JsonException
                || (error is TaskCanceledException && !cancellationToken.IsCancellationRequested))
                throw new ControlException(
                    ControlErrorKind.Failed, $"{this._server} failed the request: {error.Message}", error);
            throw;
        }
    }

    /// <summary>
    /// Sends a request without a body, its failures as <see cref="ControlException"/>
    /// </summary>
    /// <param name="client">The interface of the server</param>
    /// <param name="method">The HTTP method</param>
    /// <param name="path">The path</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">The parameters of the address</param>
    public Task SendAsync(
        ServerClient client,
        HttpMethod method,
        string path,
        CancellationToken cancellationToken,
        params IEnumerable<Parameter> parameters) =>
        this.CallAsync(token => client.SendAsync(method, path, token, parameters), cancellationToken);

    /// <summary>
    /// Reads an image, its failures as <see cref="ControlException"/>
    /// </summary>
    /// <param name="key">The key of the image, for the messages</param>
    /// <param name="send">Sends the request of the image</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The image</returns>
    /// <exception cref="ControlException">
    /// The server has no such image: <see cref="ControlErrorKind.NotFound"/>
    /// </exception>
    public Task<ControlImage> GetImageAsync(
        string key, Func<CancellationToken, Task<HttpResponseMessage>> send, CancellationToken cancellationToken)
    {
        return this.CallAsync(
            async token =>
            {
                using HttpResponseMessage response = await send(token);
                if (response.StatusCode == HttpStatusCode.NotFound)
                    throw new ControlException(ControlErrorKind.NotFound, $"{this._server} has no image {key}");

                response.EnsureSuccessStatusCode();
                string? type = response.Content.Headers.ContentType?.MediaType;
                byte[] content = await response.Content.ReadAsByteArrayAsync(token);
                return new ControlImage(
                    content, type is not null && type.StartsWith("image/", StringComparison.Ordinal) ? type : "image/jpeg");
            },
            cancellationToken);
    }

    /// <summary>
    /// Sends a request. A failure of the secure connection says why, which HTTP keeps in the failure inside its own.
    /// </summary>
    /// <param name="http">The client</param>
    /// <param name="request">The request</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The answer, read whole</returns>
    public static async Task<HttpResponseMessage> SendAsync(
        HttpClient http, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException error)
        {
            if (error.HttpRequestError != HttpRequestError.SecureConnectionError)
                throw;

            throw new HttpRequestException(
                error.HttpRequestError, error.InnerException?.Message ?? error.Message, error);
        }
    }

    /// <summary>
    /// Asks a server something with settings not saved yet
    /// </summary>
    /// <typeparam name="T">The type of the answer</typeparam>
    /// <param name="kind">The kind of the source, which begins the codes</param>
    /// <param name="call">The requests</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The answer</returns>
    /// <exception cref="ControlException">
    /// The server cannot be reached, with the code <c>{kind}_unreachable</c>, its certificate is not accepted,
    /// <c>{kind}_certificate_refused</c> with a <see cref="CertificateRefusedException"/> as its base, or it refuses
    /// the credentials, <c>{kind}_credentials_refused</c>, or a login of this kind, <c>{kind}_login_unsupported</c>
    /// </exception>
    public static async Task<T> AskAsync<T>(
        string kind, Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call(cancellationToken);
        }
        catch (Exception error)
        {
            if (cancellationToken.IsCancellationRequested || !ServerConnection.IsFailure(error))
                throw;

            string reason = error switch
            {
                HttpRequestException
                {
                    StatusCode: HttpStatusCode.Unauthorized, InnerException: NotSupportedException
                } => "login_unsupported",
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "credentials_refused",
                HttpRequestException when error.GetBaseException() is CertificateRefusedException =>
                    "certificate_refused",
                _ => "unreachable",
            };
            throw new ControlException(ControlErrorKind.Unavailable, $"{kind}_{reason}", error);
        }
    }

    /// <summary>
    /// Runs the request of a login with a code, which a server forgets after some minutes, among those of
    /// <see cref="AskAsync"/>
    /// </summary>
    /// <typeparam name="T">The type of the answer</typeparam>
    /// <param name="kind">The kind of the source, which begins the code of the failure</param>
    /// <param name="request">The request that carries the code or its secret</param>
    /// <returns>The answer</returns>
    /// <exception cref="ControlException">The server no longer has the code: <c>{kind}_code_expired</c></exception>
    public static async Task<T> AskCodeAsync<T>(string kind, Task<T> request)
    {
        try
        {
            return await request;
        }
        catch (ControlException error)
        {
            if (error.Kind != ControlErrorKind.NotFound)
                throw;

            throw new ControlException(ControlErrorKind.Unavailable, $"{kind}_code_expired", error);
        }
    }

    #endregion
}
