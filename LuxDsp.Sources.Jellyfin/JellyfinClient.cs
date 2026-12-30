// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Reflection;
using System.Text.Json.Serialization.Metadata;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Sources.Jellyfin;

/// <summary>
/// The interface of a Jellyfin server over HTTP. The token goes in the header <c>Authorization</c>, so that neither the
/// addresses nor the logs of a proxy hold it.
/// </summary>
internal sealed class JellyfinClient : IDisposable
{
    #region Constants

    /// <summary>
    /// The first version of the server LuxDSP works with
    /// </summary>
    private const int OldestVersion = 12;

    /// <summary>
    /// The name the server lists LuxDSP under, as a program and as a device
    /// </summary>
    private const string ClientName = "LuxDSP";

    #endregion

    #region Fields

    /// <summary>
    /// The address the paths are under
    /// </summary>
    private readonly Uri _root;

    /// <summary>
    /// The content of the header <c>Authorization</c>
    /// </summary>
    private readonly AuthenticationHeaderValue _authorization;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the client of a server
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="token">The token of the user; <see langword="null"/> before the login</param>
    public JellyfinClient(JellyfinServer server, string? token)
    {
        this._root = ServerAddress.Under(server.Address, "");
        string version = Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);
        string identity =
            $"Client=\"{ClientName}\", Device=\"{ClientName}\", DeviceId=\"{Uri.EscapeDataString(server.DeviceId)}\""
            + $", Version=\"{version}\"";
        this._authorization = new AuthenticationHeaderValue(
            "MediaBrowser", token is null ? identity : $"{identity}, Token=\"{Uri.EscapeDataString(token)}\"");
        this.Http = ServerHttp.Create(server.AcceptedCertificate is not null);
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
        HttpRequestMessage request = new HttpRequestMessage(
            method, new Uri(this._root, query.Length > 0 ? $"{path}?{query}" : path));
        request.Headers.Authorization = this._authorization;
        return request;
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
    public async Task<T> GetAsync<T>(
        string path,
        JsonTypeInfo<T> type,
        CancellationToken cancellationToken,
        params IEnumerable<Parameter> parameters)
    {
        using HttpRequestMessage request = this.Request(HttpMethod.Get, path, parameters);
        using HttpResponseMessage response = await this.SendAsync(request, cancellationToken);
        return await ReadAsync(path, response, type, cancellationToken);
    }

    /// <summary>
    /// Sends something that answers with data; the failures are those of <see cref="GetAsync"/>
    /// </summary>
    /// <typeparam name="TBody">What is sent</typeparam>
    /// <typeparam name="T">What is read</typeparam>
    /// <param name="path">The path</param>
    /// <param name="body">The body</param>
    /// <param name="bodyType">The JSON of the body</param>
    /// <param name="type">The JSON of the answer</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The answer</returns>
    public async Task<T> PostAsync<TBody, T>(
        string path,
        TBody body,
        JsonTypeInfo<TBody> bodyType,
        JsonTypeInfo<T> type,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = this.Request(HttpMethod.Post, path);
        request.Content = JsonContent.Create(body, bodyType);
        using HttpResponseMessage response = await this.SendAsync(request, cancellationToken);
        return await ReadAsync(path, response, type, cancellationToken);
    }

    /// <summary>
    /// Sends something whose answer has no data; the failures are those of <see cref="GetAsync"/>
    /// </summary>
    /// <typeparam name="TBody">What is sent</typeparam>
    /// <param name="path">The path</param>
    /// <param name="body">The body</param>
    /// <param name="bodyType">The JSON of the body</param>
    /// <param name="cancellationToken">Stops the request</param>
    public async Task PostAsync<TBody>(
        string path, TBody body, JsonTypeInfo<TBody> bodyType, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = this.Request(HttpMethod.Post, path);
        request.Content = JsonContent.Create(body, bodyType);
        using HttpResponseMessage response = await this.SendAsync(request, cancellationToken);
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

    /// <summary>
    /// Why the server is not one LuxDSP works with
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The reason; <see langword="null"/> without one</returns>
    public async Task<string?> ProblemAsync(CancellationToken cancellationToken)
    {
        JellyfinSystem system = await this.GetAsync(
            "System/Info/Public", JellyfinJsonContext.Default.JellyfinSystem, cancellationToken);
        return Version.TryParse(system.Version, out Version? version) && version.Major >= OldestVersion
            ? null
            : $"{system.ProductName} {system.Version} is too old: LuxDSP needs Jellyfin {OldestVersion} or later";
    }

    /// <summary>
    /// Checks that the server takes the token
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <exception cref="HttpRequestException">
    /// The token is revoked or the user is disabled, both with status 401, or the server cannot be reached
    /// </exception>
    public async Task CheckAccessAsync(CancellationToken cancellationToken)
    {
        try
        {
            await this.SendAsync(HttpMethod.Get, "Users/Me", cancellationToken);
        }
        catch (HttpRequestException error)
        {
            if (error.StatusCode != HttpStatusCode.Forbidden)
                throw;

            throw new HttpRequestException("the user is disabled", error, HttpStatusCode.Unauthorized);
        }
    }

    /// <summary>
    /// The music libraries the user has access to
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The libraries; the failures are those of <see cref="GetAsync"/></returns>
    public async Task<IReadOnlyList<MusicFolder>> GetMusicFoldersAsync(CancellationToken cancellationToken)
    {
        JellyfinPage views = await this.GetAsync(
            "UserViews", JellyfinJsonContext.Default.JellyfinPage, cancellationToken);
        return
        [
            .. views.Items
                .Where(view => view.CollectionType == "music")
                .Select(view => new MusicFolder(view.Id, view.Name ?? view.Id)),
        ];
    }

    /// <summary>
    /// Opens the web socket the server tells its changes on
    /// </summary>
    /// <param name="cancellationToken">Stops the opening</param>
    /// <returns>The open socket</returns>
    /// <exception cref="WebSocketException">The server cannot be reached or refused it</exception>
    public async Task<ClientWebSocket> OpenSocketAsync(CancellationToken cancellationToken)
    {
        UriBuilder address = new UriBuilder(new Uri(this._root, "socket"));
        address.Scheme = address.Scheme == Uri.UriSchemeHttps ? Uri.UriSchemeWss : Uri.UriSchemeWs;
        ClientWebSocket socket = new ClientWebSocket();
        try
        {
            socket.Options.SetRequestHeader("Authorization", this._authorization.ToString());
            await socket.ConnectAsync(address.Uri, this.Http, cancellationToken);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public void Dispose() => this.Http.Dispose();

    #endregion

    #region Private methods

    /// <summary>
    /// Sends a request and checks its answer
    /// </summary>
    /// <param name="request">The request</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The answer of a request that succeeded</returns>
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response = await ServerCalls.SendAsync(this.Http, request, cancellationToken);
        if (response.IsSuccessStatusCode)
            return response;

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new ControlException(ControlErrorKind.NotFound, "Jellyfin has no such item");

            throw new HttpRequestException(
                $"{request.RequestUri!.AbsolutePath} answered {(int)response.StatusCode}", null, response.StatusCode);
        }
    }

    /// <summary>
    /// Reads the data of an answer
    /// </summary>
    /// <typeparam name="T">What is read</typeparam>
    /// <param name="path">The path of the request</param>
    /// <param name="response">The answer</param>
    /// <param name="type">The JSON of the answer</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The data</returns>
    private static async Task<T> ReadAsync<T>(
        string path, HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync(type, cancellationToken)
        ?? throw new InvalidDataException($"{path} answered without data");

    #endregion

    #region Properties

    /// <summary>
    /// The client the requests go through
    /// </summary>
    public HttpClient Http { get; }

    #endregion
}
