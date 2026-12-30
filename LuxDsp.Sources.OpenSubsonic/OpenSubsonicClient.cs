// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LuxDsp.Sources.OpenSubsonic;

/// <summary>
/// The answer to a method
/// </summary>
/// <param name="Response">The answer</param>
/// <param name="Total">The items of the whole list, where the server tells it in <c>X-Total-Count</c></param>
internal sealed record SubsonicResult(SubsonicResponse Response, int? Total);

/// <summary>
/// The OpenSubsonic interface of a server over HTTP. The parameters go in the body of a <c>POST</c>, the extension
/// <c>formPost</c>, so that neither the addresses nor the logs of a proxy hold the token of the user. The token is the
/// MD5 of the password and a salt, new at each request.
/// </summary>
internal sealed class OpenSubsonicClient : IDisposable
{
    #region Constants

    /// <summary>
    /// The version of the interface the requests are of
    /// </summary>
    private const string Version = "1.16.1";

    /// <summary>
    /// The name the server lists LuxDSP under
    /// </summary>
    private const string ClientName = "LuxDSP";

    /// <summary>
    /// The error of an item that does not exist
    /// </summary>
    private const int NotFound = 70;

    #endregion

    #region Fields

    /// <summary>
    /// The address the methods are under
    /// </summary>
    private readonly Uri _methods;

    /// <summary>
    /// The user and the password
    /// </summary>
    private readonly Credentials _credentials;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the client of a server
    /// </summary>
    /// <param name="settings">The settings of the server</param>
    public OpenSubsonicClient(OpenSubsonicSourceSettings settings)
    {
        this._methods = new Uri(settings.Address.AbsoluteUri.TrimEnd('/') + "/rest/");
        this._credentials = settings.Credentials;
        this.Http = ServerHttp.Create(settings.AcceptedCertificate);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The request of a method
    /// </summary>
    /// <param name="method">The name of the method</param>
    /// <param name="parameters">Its parameters</param>
    /// <returns>The request</returns>
    public HttpRequestMessage Request(string method, params IEnumerable<KeyValuePair<string, string>> parameters)
    {
        string salt = RandomNumberGenerator.GetHexString(16, lowercase: true);
        string token = Convert.ToHexStringLower(
            MD5.HashData(Encoding.UTF8.GetBytes(this._credentials.Password + salt)));
        return new HttpRequestMessage(HttpMethod.Post, new Uri(this._methods, method))
        {
            Content = new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("u", this._credentials.Username),
                new KeyValuePair<string, string>("t", token),
                new KeyValuePair<string, string>("s", salt),
                new KeyValuePair<string, string>("v", Version),
                new KeyValuePair<string, string>("c", ClientName),
                new KeyValuePair<string, string>("f", "json"),
                .. parameters,
            ]),
        };
    }

    /// <summary>
    /// Calls a method that answers with data
    /// </summary>
    /// <param name="method">The name of the method</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">Its parameters</param>
    /// <returns>The answer</returns>
    /// <exception cref="HttpRequestException">
    /// The server cannot be reached or failed, or refused the credentials: status 401
    /// </exception>
    /// <exception cref="InvalidDataException">The server refused the method</exception>
    /// <exception cref="ControlException">No such item: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<SubsonicResult> CallAsync(
        string method, CancellationToken cancellationToken, params IEnumerable<KeyValuePair<string, string>> parameters)
    {
        using HttpResponseMessage response = await this.SendAsync(method, parameters, cancellationToken);
        return await ReadAsync(method, response, cancellationToken);
    }

    /// <summary>
    /// The music libraries the user has access to
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The libraries; the failures are those of <see cref="CallAsync"/></returns>
    public async Task<IReadOnlyList<MusicFolder>> GetMusicFoldersAsync(CancellationToken cancellationToken)
    {
        SubsonicResponse response = (await this.CallAsync("getMusicFolders", cancellationToken)).Response;
        return [.. (response.MusicFolders?.Items ?? []).Select(
            folder => new MusicFolder($"{folder.Id}", folder.Name ?? $"{folder.Id}"))];
    }

    /// <summary>
    /// Calls a method that answers with a file
    /// </summary>
    /// <param name="method">The name of the method</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">Its parameters</param>
    /// <returns>The answer, which the caller disposes; the failures are those of <see cref="CallAsync"/></returns>
    public async Task<HttpResponseMessage> GetFileAsync(
        string method, CancellationToken cancellationToken, params IEnumerable<KeyValuePair<string, string>> parameters)
    {
        HttpResponseMessage response = await this.SendAsync(method, parameters, cancellationToken);
        if (response.Content.Headers.ContentType?.MediaType != "application/json")
            return response;

        using (response)
        {
            await ReadAsync(method, response, cancellationToken);
            throw new InvalidDataException($"{method} answered without a file");
        }
    }

    /// <inheritdoc/>
    public void Dispose() => this.Http.Dispose();

    #endregion

    #region Private methods

    /// <summary>
    /// Sends a request. A failure of the secure connection says why, which HTTP keeps in the failure inside its own.
    /// </summary>
    /// <param name="method">The name of the method</param>
    /// <param name="parameters">Its parameters</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The answer</returns>
    private async Task<HttpResponseMessage> SendAsync(
        string method, IEnumerable<KeyValuePair<string, string>> parameters, CancellationToken cancellationToken)
    {
        try
        {
            using HttpRequestMessage request = this.Request(method, parameters);
            return await this.Http.SendAsync(request, cancellationToken);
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
    /// Reads the answer of a method. The server answers its refusals with status 200 and the error in the body.
    /// </summary>
    /// <param name="method">The name of the method</param>
    /// <param name="response">The answer</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The answer of a successful method</returns>
    private static async Task<SubsonicResult> ReadAsync(
        string method, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        response.EnsureSuccessStatusCode();
        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        SubsonicAnswer? answer = await JsonSerializer.DeserializeAsync(
            body, SubsonicJsonContext.Default.SubsonicAnswer, cancellationToken);
        SubsonicResponse read = answer?.Response ?? throw new InvalidDataException(
            $"{method} answered without a response");
        if (read.Status == "ok")
        {
            int? total = response.Headers.TryGetValues("X-Total-Count", out IEnumerable<string>? values)
                && int.TryParse(values.First(), NumberStyles.None, CultureInfo.InvariantCulture, out int count)
                ? count
                : null;
            return new SubsonicResult(read, total);
        }

        string message = $"{method}: {read.Error?.Message ?? "no reason"}";
        throw read.Error?.Code switch
        {
            // Wrong credentials and the kinds of authentication the server does not take for the user
            >= 40 and <= 44 => new HttpRequestException(message, null, HttpStatusCode.Unauthorized),
            NotFound => new ControlException(ControlErrorKind.NotFound, message),
            _ => new InvalidDataException(message),
        };
    }

    #endregion

    #region Properties

    /// <summary>
    /// The client the requests go through
    /// </summary>
    public HttpClient Http { get; }

    #endregion
}
