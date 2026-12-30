// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxDsp.Sources.Plex;
using LuxHPA.Api.Json;
using System.Text.Json.Serialization.Metadata;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// A Plex server between the server and the API: the login at <c>plex.tv</c>, the choice of a server of the account,
/// which saves the source, and the music libraries. The tokens never leave LuxDSP.
/// </summary>
public sealed class PlexSourceApi : MusicServerSourceApi<PlexSourceSettings, M.SourceUpdate.Plex>
{
    #region Fields

    /// <summary>
    /// Asks <c>plex.tv</c> and the servers
    /// </summary>
    private readonly PlexAccess _access;

    /// <summary>
    /// The logins the user approves at <c>plex.tv</c>
    /// </summary>
    private readonly StartedLogins<StartedPin> _logins = new StartedLogins<StartedPin>("plex_pin_expired");

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the source
    /// </summary>
    /// <param name="providers">The providers of the registered sources</param>
    /// <param name="access">Asks <c>plex.tv</c> and the servers</param>
    public PlexSourceApi(IEnumerable<ISourceProvider> providers, PlexAccess access)
        : base(providers)
    {
        this._access = access;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override M.SourceSettings ToModel(SourceSettings settings)
    {
        PlexSourceSettings source = (PlexSourceSettings)settings;

        return new M.SourceSettings.Plex(
            new M.PlexServer(source.Server.Id, source.Server.Name),
            source.Server.Address.OriginalString,
            source.Server.AcceptedCertificate,
            ToModels(source.MusicFolders));
    }

    /// <inheritdoc/>
    /// <exception cref="ApiError">
    /// No server is stored, with the code <c>plex_login_required</c>
    /// </exception>
    public override SourceSettings ToDomain(M.SourceUpdate update, SourceSettings? stored)
    {
        M.SourceUpdate.Plex source = (M.SourceUpdate.Plex)update;
        if (stored is not PlexSourceSettings saved)
            throw LoginRequired();
        return new PlexSourceSettings(
            saved.Server with { AcceptedCertificate = source.AcceptedCertificate },
            saved.Login,
            ToFolders(source.Libraries));
    }

    /// <inheritdoc/>
    public override string Address(SourceSettings settings) =>
        ((PlexSourceSettings)settings).Server.Address.AbsoluteUri;

    /// <inheritdoc/>
    public override void Map(RouteGroupBuilder session)
    {
        base.Map(session);

        // The code of a login, which the user types at plex.tv
        session.MapPost("/settings/plex-login", async (HttpContext http) =>
        {
            PlexPin pin = await AskAsync(null, () => this._access.StartPinAsync(http.RequestAborted));
            this._logins.Start(new StartedPin(pin));
            return TypedResults.Json(
                new M.PlexPin(pin.Code, pin.Link.AbsoluteUri), ApiJsonContext.Relaxed.PlexPin);
        });

        // Asked every few seconds: the servers of the account once the user approved the login
        session.MapPost("/settings/plex-login/servers", async (HttpContext http) =>
        {
            M.PlexPin request = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.PlexPin);
            StartedPin started = this._logins.Of(request.Code);
            started.Servers ??= await AskAsync(null, () => this.ApprovedServersAsync(started, http.RequestAborted));
            return TypedResults.Json(
                new M.PlexLogin(started.Servers is null ? null : ToModels(started.Servers)),
                ApiJsonContext.Relaxed.PlexLogin);
        });

        // The servers of the account of the saved source, to change server with the same login
        session.MapGetAndHead("/settings/plex-servers", async (HttpContext http, SettingsStore settings) =>
            TypedResults.Json(
                ToModels(await this.StoredServersAsync(settings, http.RequestAborted)),
                ApiJsonContext.Relaxed.ListPlexServer));

        // Finds the server where it answers and saves the source: the libraries chosen stay with their server
        session.MapPost("/settings/plex-server", async (
            HttpContext http, SettingsStore settings, SourceApis sources, ILogger<SettingsStore> logger) =>
        {
            M.PlexServerChoice choice = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.PlexServerChoice);
            StartedPin? started = choice.Code is null ? null : this._logins.Of(choice.Code);
            IReadOnlyList<PlexAccountServer> servers = started is null
                ? await this.StoredServersAsync(settings, http.RequestAborted)
                : started.Servers ?? [];
            PlexAccountServer chosen = servers.FirstOrDefault(server => server.Id == choice.Id)
                ?? throw ApiError.NotFound("plex_server");
            PlexServer found = await AskAsync(
                choice.AcceptedCertificate,
                () => this._access.ConnectAsync(chosen, choice.AcceptedCertificate, http.RequestAborted));
            M.RuntimeSettings saved = await SaveAsync(
                current => new PlexSourceSettings(
                    found,
                    chosen.Login,
                    current is PlexSourceSettings same && same.Server.Id == found.Id ? same.MusicFolders : []),
                settings,
                sources,
                logger);
            if (started is not null)
                this._logins.End(started);
            return TypedResults.Json(saved, ApiJsonContext.Relaxed.RuntimeSettings);
        });
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override Task<IReadOnlyList<MusicFolder>> ReadMusicFoldersAsync(
        PlexSourceSettings settings, CancellationToken cancellationToken) =>
        this._access.ReadMusicFoldersAsync(settings.Server, settings.Login, cancellationToken);

    /// <inheritdoc/>
    protected override string? AcceptedCertificate(PlexSourceSettings settings) => settings.Server.AcceptedCertificate;

    #endregion

    #region Private methods

    /// <summary>
    /// The servers of the account of a login
    /// </summary>
    /// <param name="started">The login</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The servers; <see langword="null"/> until the user approves the login</returns>
    private async Task<IReadOnlyList<PlexAccountServer>?> ApprovedServersAsync(
        StartedPin started, CancellationToken cancellationToken) =>
        await this._access.FinishPinAsync(started.Pin.Id, cancellationToken) is string accountToken
            ? await this._access.GetServersAsync(accountToken, cancellationToken)
            : null;

    /// <summary>
    /// The servers of the account of the saved source
    /// </summary>
    /// <param name="settings">The stored settings</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The servers</returns>
    /// <exception cref="ApiError">No account is stored, or <c>plex.tv</c> failed</exception>
    private Task<IReadOnlyList<PlexAccountServer>> StoredServersAsync(
        SettingsStore settings, CancellationToken cancellationToken) =>
        settings.Current.Source is PlexSourceSettings { Login: PlexLogin login }
            ? AskAsync(null, () => this._access.GetServersAsync(login.AccountToken, cancellationToken))
            : throw LoginRequired();

    /// <summary>
    /// The failure of what needs a login that is not stored
    /// </summary>
    /// <returns>The failure</returns>
    private static ApiError LoginRequired() => ApiError.Unprocessable("plex_login_required");

    /// <summary>
    /// The models of the servers of an account
    /// </summary>
    /// <param name="servers">The servers</param>
    /// <returns>The models</returns>
    private static List<M.PlexServer> ToModels(IReadOnlyList<PlexAccountServer> servers) =>
        [.. servers.Select(server => new M.PlexServer(server.Id, server.Name))];

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => PlexSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override JsonTypeInfo<M.SourceUpdate.Plex> UpdateJson => ApiJsonContext.Relaxed.SourceUpdatePlex;

    #endregion

    #region Nested classes

    /// <summary>
    /// A login that has not saved a source yet
    /// </summary>
    /// <param name="Pin">The PIN</param>
    private sealed record StartedPin(PlexPin Pin) : StartedLogin(Pin.Code)
    {
        #region Properties

        /// <summary>
        /// The servers of the account, with their tokens; <see langword="null"/> until the user approves the PIN
        /// </summary>
        public IReadOnlyList<PlexAccountServer>? Servers { get; set; }

        #endregion
    }

    #endregion
}
