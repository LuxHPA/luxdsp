// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Sources.Plex;

/// <summary>
/// The interface of a Plex server over HTTP. The token goes in a header, so that neither the addresses nor the logs of
/// a proxy hold it.
/// </summary>
internal sealed class PlexClient : PlexHttp
{
    #region Constants

    /// <summary>
    /// The path of who the server is
    /// </summary>
    public const string Identity = "identity";

    #endregion

    #region Static fields

    /// <summary>
    /// The longest an address is waited for while there is another one to try
    /// </summary>
    private static readonly TimeSpan s_addressPatience = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The first version of the server with the documented interface
    /// </summary>
    private static readonly Version s_oldestVersion = new Version(1, 41, 9);

    #endregion

    #region Fields

    /// <summary>
    /// The server
    /// </summary>
    private readonly PlexServer _server;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the client of a server
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="login">The access to it; <see langword="null"/> before the login</param>
    /// <param name="plexTv">The addresses of <c>plex.tv</c>, which renews the token</param>
    /// <param name="renewed">Takes each new token of the server; <see langword="null"/> when nobody keeps it</param>
    public PlexClient(PlexServer server, PlexLogin? login, PlexTvAddresses plexTv, Action<string>? renewed = null)
        : base(
            "Plex",
            server.Address,
            server.ClientId,
            ServerHttp.Create(
                server.AcceptedCertificate, login is null ? null : new PlexToken(plexTv, server, login, renewed)))
    {
        this._server = server;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Reads something; the failures are those of <see cref="ServerClient.GetAsync"/>
    /// </summary>
    /// <param name="path">The path</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">The parameters of the address</param>
    /// <returns>The content of the answer</returns>
    public Task<PlexContainer> ReadAsync(
        string path, CancellationToken cancellationToken, params IEnumerable<Parameter> parameters) =>
        this.AnswerAsync(HttpMethod.Get, path, cancellationToken, parameters);

    /// <summary>
    /// Creates something; the failures are those of <see cref="ServerClient.GetAsync"/>
    /// </summary>
    /// <param name="path">The path</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">The parameters of the address</param>
    /// <returns>The content of the answer</returns>
    public Task<PlexContainer> CreateAsync(
        string path, CancellationToken cancellationToken, params IEnumerable<Parameter> parameters) =>
        this.AnswerAsync(HttpMethod.Post, path, cancellationToken, parameters);

    /// <summary>
    /// Reads who the server is, which it tells anyone
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The id and the version of the server</returns>
    public Task<PlexContainer> GetIdentityAsync(CancellationToken cancellationToken) =>
        this.ReadAsync(Identity, cancellationToken);

    /// <summary>
    /// Finds the server at the first of its addresses it answers at, where the requests go from then on. An address
    /// with another server is skipped, unless the id of the server is not known yet.
    /// </summary>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The answer of <see cref="GetIdentityAsync"/></returns>
    /// <exception cref="InvalidDataException">Another server answers at the last address</exception>
    public async Task<PlexContainer> ReachAsync(CancellationToken cancellationToken)
    {
        foreach (Uri address in this._server.OtherAddresses.Prepend(this._server.Address).SkipLast(1))
        {
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(s_addressPatience);
            try
            {
                return await this.ReachAsync(address, limit.Token);
            }
            catch (Exception error)
            {
                if (cancellationToken.IsCancellationRequested || !ServerConnection.IsFailure(error))
                    throw;
            }
        }
        return await this.ReachAsync(
            this._server.OtherAddresses.LastOrDefault(this._server.Address), cancellationToken);
    }

    /// <summary>
    /// Why a server is too old for LuxDSP
    /// </summary>
    /// <param name="identity">The answer of <see cref="GetIdentityAsync"/></param>
    /// <returns>The reason; <see langword="null"/> without one</returns>
    public static string? VersionProblem(PlexContainer identity) =>
        Version.TryParse(identity.Version?.Split('-')[0], out Version? version) && version >= s_oldestVersion
            ? null
            : $"Plex Media Server {identity.Version} is too old: LuxDSP needs {s_oldestVersion} or later";

    /// <summary>
    /// The music libraries of the server
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The libraries</returns>
    public async Task<IReadOnlyList<PlexDirectory>> GetMusicLibrariesAsync(CancellationToken cancellationToken)
    {
        PlexContainer libraries = await this.ReadAsync("library/sections", cancellationToken);
        return [.. (libraries.Directory ?? []).Where(library => library.Type == "artist")];
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Finds the server at an address
    /// </summary>
    /// <param name="address">The address</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The answer of <see cref="GetIdentityAsync"/></returns>
    /// <exception cref="InvalidDataException">Another server answers</exception>
    private async Task<PlexContainer> ReachAsync(Uri address, CancellationToken cancellationToken)
    {
        Uri root = ServerAddress.Under(address, "");
        PlexContainer identity = await this.ReadAsync(new Uri(root, Identity).AbsoluteUri, cancellationToken);
        if (this._server.Id.Length > 0 && identity.MachineIdentifier != this._server.Id)
            throw new InvalidDataException($"another server answers at {address}");

        this.Root = root;
        return identity;
    }

    /// <summary>
    /// Sends a request that answers with a container
    /// </summary>
    /// <param name="method">The HTTP method</param>
    /// <param name="path">The path</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">The parameters of the address</param>
    /// <returns>The content of the answer</returns>
    private async Task<PlexContainer> AnswerAsync(
        HttpMethod method, string path, CancellationToken cancellationToken, IEnumerable<Parameter> parameters) =>
        (await this.AskAsync(method, path, null, PlexJsonContext.Default.PlexAnswer, cancellationToken, parameters))
        .MediaContainer;

    #endregion
}
