// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json.Serialization.Metadata;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Sources.Jellyfin;

/// <summary>
/// The interface of a Jellyfin server over HTTP. The token goes in the header <c>Authorization</c>, so that neither the
/// addresses nor the logs of a proxy hold it.
/// </summary>
internal sealed class JellyfinClient : ServerClient
{
    #region Constants

    /// <summary>
    /// The first version of the server LuxDSP works with
    /// </summary>
    private const int OldestVersion = 12;

    #endregion

    #region Fields

    /// <summary>
    /// The content of the header <c>Authorization</c>
    /// </summary>
    private readonly AuthenticationHeaderValue _authorization;

    /// <summary>
    /// Whether the requests carry the token of a user
    /// </summary>
    private readonly bool _loggedIn;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the client of a server
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="token">The token of the user; <see langword="null"/> before the login</param>
    public JellyfinClient(JellyfinServer server, string? token)
        : base("Jellyfin", server.Address, ServerHttp.Create(server.AcceptedCertificate))
    {
        string identity =
            $"Client=\"{ClientName}\", Device=\"{ClientName}\", DeviceId=\"{Uri.EscapeDataString(server.DeviceId)}\""
            + $", Version=\"{ClientVersion}\"";
        this._authorization = new AuthenticationHeaderValue(
            "MediaBrowser", token is null ? identity : $"{identity}, Token=\"{Uri.EscapeDataString(token)}\"");
        this._loggedIn = token is not null;
        this.Http.DefaultRequestHeaders.Authorization = this._authorization;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Sends something that answers with data; the failures are those of <see cref="ServerClient.GetAsync"/>
    /// </summary>
    /// <typeparam name="TBody">What is sent</typeparam>
    /// <typeparam name="T">What is read</typeparam>
    /// <param name="path">The path</param>
    /// <param name="body">The body</param>
    /// <param name="bodyType">The JSON of the body</param>
    /// <param name="type">The JSON of the answer</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The answer</returns>
    public Task<T> PostAsync<TBody, T>(
        string path,
        TBody body,
        JsonTypeInfo<TBody> bodyType,
        JsonTypeInfo<T> type,
        CancellationToken cancellationToken) =>
        this.AskAsync(HttpMethod.Post, path, JsonContent.Create(body, bodyType), type, cancellationToken);

    /// <summary>
    /// Sends something whose answer has no data; the failures are those of <see cref="ServerClient.GetAsync"/>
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
            using HttpRequestMessage request = this.Request(HttpMethod.Get, "Users/Me");
            using HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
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
    /// <returns>The libraries; the failures are those of <see cref="ServerClient.GetAsync"/></returns>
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
        UriBuilder address = new UriBuilder(new Uri(this.Root, "socket"));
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

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    /// <exception cref="HttpRequestException">
    /// The server refused the request; with status 401 the token, and with 403 what the user has no permission for
    /// </exception>
    /// <remarks>
    /// The server answers 401 also for a library or a deletion the user has no permission for
    /// </remarks>
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await base.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException error)
        {
            if (error.StatusCode != HttpStatusCode.Unauthorized || !this._loggedIn)
                throw;

            await this.CheckAccessAsync(cancellationToken);
            throw new HttpRequestException("the user has no permission", error, HttpStatusCode.Forbidden);
        }
    }

    #endregion
}
