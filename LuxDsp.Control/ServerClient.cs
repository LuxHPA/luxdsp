// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Serialization.Metadata;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Control;

/// <summary>
/// The interface of a music server that answers over HTTP with a status and JSON. The interface of each music server
/// derives from it and adds its own requests.
/// </summary>
public abstract class ServerClient : IDisposable
{
    #region Constants

    /// <summary>
    /// The name the music servers list LuxDSP under
    /// </summary>
    public const string ClientName = "LuxDSP";

    #endregion

    #region Fields

    /// <summary>
    /// The name of the music server in the messages
    /// </summary>
    private readonly string _server;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the client of a server
    /// </summary>
    /// <param name="server">The name of the music server in the messages</param>
    /// <param name="address">The address of the server, which the paths are under</param>
    /// <param name="http">The client the requests go through, with the headers they all carry</param>
    protected ServerClient(string server, Uri address, HttpClient http)
    {
        this._server = server;
        this.Root = ServerAddress.Under(address, "");
        this.Http = http;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Creates a request
    /// </summary>
    /// <param name="method">The HTTP method</param>
    /// <param name="path">The path</param>
    /// <param name="parameters">The parameters of the address</param>
    /// <returns>The request</returns>
    public HttpRequestMessage Request(HttpMethod method, string path, params IEnumerable<Parameter> parameters)
    {
        string query = string.Join('&', parameters.Select(
            parameter => $"{parameter.Key}={Uri.EscapeDataString(parameter.Value)}"));
        return new HttpRequestMessage(method, new Uri(this.Root, query.Length > 0 ? $"{path}?{query}" : path));
    }

    /// <summary>
    /// Reads something
    /// </summary>
    /// <typeparam name="T">What is read</typeparam>
    /// <param name="path">The path</param>
    /// <param name="type">The JSON of the answer</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">The parameters of the address</param>
    /// <returns>The answer</returns>
    /// <exception cref="HttpRequestException">
    /// The server cannot be reached or refused the request; the token, with status 401
    /// </exception>
    /// <exception cref="ControlException">No such item: <see cref="ControlErrorKind.NotFound"/></exception>
    public Task<T> GetAsync<T>(
        string path,
        JsonTypeInfo<T> type,
        CancellationToken cancellationToken,
        params IEnumerable<Parameter> parameters) =>
        this.AskAsync(HttpMethod.Get, path, null, type, cancellationToken, parameters);

    /// <summary>
    /// Sends something that answers with data; the failures are those of <see cref="GetAsync"/>
    /// </summary>
    /// <typeparam name="T">What is read</typeparam>
    /// <param name="method">The HTTP method</param>
    /// <param name="path">The path</param>
    /// <param name="content">The body; <see langword="null"/> for none</param>
    /// <param name="type">The JSON of the answer</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">The parameters of the address</param>
    /// <returns>The answer</returns>
    public async Task<T> AskAsync<T>(
        HttpMethod method,
        string path,
        HttpContent? content,
        JsonTypeInfo<T> type,
        CancellationToken cancellationToken,
        params IEnumerable<Parameter> parameters)
    {
        using HttpRequestMessage request = this.Request(method, path, parameters);
        request.Content = content;
        using HttpResponseMessage response = await this.SendAsync(request, cancellationToken);
        return await response.Content.ReadFromJsonAsync(type, cancellationToken)
            ?? throw new InvalidDataException($"{path} answered without data");
    }

    /// <summary>
    /// Sends a request without a body; the failures are those of <see cref="GetAsync"/>
    /// </summary>
    /// <param name="method">The HTTP method</param>
    /// <param name="path">The path</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">The parameters of the address</param>
    public async Task SendAsync(
        HttpMethod method, string path, CancellationToken cancellationToken, params IEnumerable<Parameter> parameters)
    {
        using HttpRequestMessage request = this.Request(method, path, parameters);
        using HttpResponseMessage response = await this.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Reads a file
    /// </summary>
    /// <param name="path">The path</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">The parameters of the address</param>
    /// <returns>The answer, whatever its status, which the caller disposes</returns>
    public async Task<HttpResponseMessage> GetFileAsync(
        string path, CancellationToken cancellationToken, params IEnumerable<Parameter> parameters)
    {
        using HttpRequestMessage request = this.Request(HttpMethod.Get, path, parameters);
        return await ServerCalls.SendAsync(this.Http, request, cancellationToken);
    }

    /// <inheritdoc/>
    public void Dispose() => this.Http.Dispose();

    #endregion

    #region Protected methods

    /// <summary>
    /// Sends a request and checks its answer
    /// </summary>
    /// <param name="request">The request</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The answer of a request that succeeded</returns>
    protected virtual async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response = await ServerCalls.SendAsync(this.Http, request, cancellationToken);
        if (response.IsSuccessStatusCode)
            return response;

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new ControlException(ControlErrorKind.NotFound, $"{this._server} has no such item");

            throw new HttpRequestException(
                $"{request.RequestUri!.AbsolutePath} answered {(int)response.StatusCode}", null, response.StatusCode);
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// The client the requests go through
    /// </summary>
    public HttpClient Http { get; }

    /// <summary>
    /// The address the paths are under
    /// </summary>
    protected Uri Root { get; set; }

    /// <summary>
    /// The version the music servers list LuxDSP with
    /// </summary>
    protected static string ClientVersion { get; } =
        Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);

    #endregion
}
