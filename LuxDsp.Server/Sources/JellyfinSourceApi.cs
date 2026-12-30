// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxDsp.Sources.Jellyfin;
using LuxHPA.Api.Json;
using System.Text.Json.Serialization.Metadata;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// A Jellyfin server between the server and the API: the search of the servers of the network, the logins and the music
/// libraries. A login saves the source at once, since the server revokes the token before it of the same user: the
/// token never leaves LuxDSP, and goes only to the address it was saved for.
/// </summary>
public sealed class JellyfinSourceApi : MusicServerSourceApi<JellyfinSourceSettings, M.SourceUpdate.Jellyfin>
{
    #region Fields

    /// <summary>
    /// The id LuxDSP has among the devices of the servers
    /// </summary>
    private readonly string _deviceId;

    /// <summary>
    /// The Quick Connects the user approves
    /// </summary>
    private readonly StartedLogins<StartedQuickConnect> _logins =
        new StartedLogins<StartedQuickConnect>("jellyfin_quick_connect_expired");

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the source
    /// </summary>
    /// <param name="providers">The providers of the registered sources</param>
    /// <param name="deviceId">The id LuxDSP has among the devices of the servers</param>
    public JellyfinSourceApi(IEnumerable<ISourceProvider> providers, string deviceId)
        : base(providers)
    {
        this._deviceId = deviceId;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override M.SourceSettings ToModel(SourceSettings settings)
    {
        JellyfinSourceSettings source = (JellyfinSourceSettings)settings;

        return new M.SourceSettings.Jellyfin(
            source.Server.Address.OriginalString,
            source.Login.Username,
            source.Server.AcceptedCertificate,
            ToModels(source.MusicFolders));
    }

    /// <inheritdoc/>
    /// <exception cref="ApiError">
    /// No login is stored for the address of the save, with the code <c>jellyfin_login_required</c>
    /// </exception>
    public override SourceSettings ToDomain(M.SourceUpdate update, SourceSettings? stored)
    {
        M.SourceUpdate.Jellyfin source = (M.SourceUpdate.Jellyfin)update;
        JellyfinServer server = this.ServerOf(source);
        if (stored is not JellyfinSourceSettings saved || saved.Server.Address != server.Address)
            throw ApiError.Unprocessable("jellyfin_login_required");
        return new JellyfinSourceSettings(server, saved.Login, ToFolders(source.Libraries));
    }

    /// <inheritdoc/>
    public override string Address(SourceSettings settings) =>
        ((JellyfinSourceSettings)settings).Server.Address.AbsoluteUri;

    /// <inheritdoc/>
    public override void Map(RouteGroupBuilder session)
    {
        base.Map(session);

        // The servers that answer on the networks of this machine
        session.MapGetAndHead("/settings/jellyfin-servers", async (HttpContext http) =>
            TypedResults.Json(
                (await JellyfinAccess.SearchAsync(http.RequestAborted))
                    .Select(server => new M.FoundJellyfinServer(server.Name, server.Address.OriginalString))
                    .ToList(),
                ApiJsonContext.Relaxed.ListFoundJellyfinServer));

        session.MapPost("/settings/jellyfin-login", async (
            HttpContext http, SettingsStore settings, SourceApis sources, ILogger<SettingsStore> logger) =>
        {
            M.JellyfinPasswordLogin request =
                await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.JellyfinPasswordLogin);
            JellyfinServer server = this.CheckedServerOf(request.Source);
            Credentials credentials =
                new Credentials(request.Credentials.Username, request.Credentials.Password ?? string.Empty);
            M.RuntimeSettings saved = await SaveLoginAsync(
                server,
                request.Source,
                () => JellyfinAccess.LogInAsync(server, credentials, CancellationToken.None),
                settings,
                sources,
                logger);
            return TypedResults.Json(saved, ApiJsonContext.Relaxed.RuntimeSettings);
        });

        // The code of a Quick Connect, which the user types on a device where they are logged in
        session.MapPost("/settings/jellyfin-quick-connect", async (HttpContext http) =>
        {
            M.SourceUpdate.Jellyfin source = await ApiJson.ReadAsync(http, this.UpdateJson);
            JellyfinServer server = this.CheckedServerOf(source);
            QuickConnect quickConnect = await AskAsync(
                server.AcceptedCertificate, () => JellyfinAccess.StartQuickConnectAsync(server, http.RequestAborted));
            this._logins.Start(new StartedQuickConnect(server, source, quickConnect));
            return TypedResults.Json(
                new M.JellyfinQuickConnect(quickConnect.Code), ApiJsonContext.Relaxed.JellyfinQuickConnect);
        });

        // Asked every few seconds: logs in the user once they approved the Quick Connect
        session.MapPost("/settings/jellyfin-quick-connect/login", async (
            HttpContext http, SettingsStore settings, SourceApis sources, ILogger<SettingsStore> logger) =>
        {
            M.JellyfinQuickConnect request =
                await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.JellyfinQuickConnect);
            StartedQuickConnect started = this._logins.Of(request.Code);
            JellyfinServer server = started.Server;
            string secret = started.QuickConnect.Secret;
            M.RuntimeSettings? saved = null;
            if (await AskAsync(
                server.AcceptedCertificate,
                () => JellyfinAccess.IsQuickConnectApprovedAsync(server, secret, http.RequestAborted)))
                saved = await SaveLoginAsync(
                    server,
                    started.Source,
                    () => JellyfinAccess.FinishQuickConnectAsync(server, secret, CancellationToken.None),
                    settings,
                    sources,
                    logger);
            return TypedResults.Json(new M.JellyfinLogin(saved), ApiJsonContext.Relaxed.JellyfinLogin);
        });
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override Task<IReadOnlyList<MusicFolder>> ReadMusicFoldersAsync(
        JellyfinSourceSettings settings, CancellationToken cancellationToken) =>
        JellyfinAccess.ReadMusicFoldersAsync(settings.Server, settings.Login, cancellationToken);

    /// <inheritdoc/>
    protected override string? AcceptedCertificate(JellyfinSourceSettings settings) =>
        settings.Server.AcceptedCertificate;

    #endregion

    #region Private methods

    /// <summary>
    /// The server of a source
    /// </summary>
    /// <param name="source">The source</param>
    /// <returns>The server</returns>
    /// <exception cref="SettingsUpdateException">The address is not one</exception>
    private JellyfinServer ServerOf(M.SourceUpdate.Jellyfin source) =>
        new JellyfinServer(ParseAddress(source.Address), source.AcceptedCertificate, this._deviceId);

    /// <summary>
    /// The server of a source to log in to, whose settings are valid but for the login
    /// </summary>
    /// <param name="source">The source</param>
    /// <returns>The server</returns>
    /// <exception cref="SettingsUpdateException">The settings are not valid</exception>
    private JellyfinServer CheckedServerOf(M.SourceUpdate.Jellyfin source)
    {
        JellyfinServer server = this.ServerOf(source);
        Check(ServerAddress.Problem(server.Address, server.AcceptedCertificate)
            ?? MusicFolder.Problem(ToFolders(source.Libraries)));
        return server;
    }

    /// <summary>
    /// Logs a user in and saves the source with the token, over the settings in force
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="source">The source</param>
    /// <param name="logIn">
    /// Logs in, to the end also when the client leaves: the server revokes the token in use all the same
    /// </param>
    /// <param name="settings">The stored settings</param>
    /// <param name="sources">The sources, which map the settings of their kind</param>
    /// <param name="logger">The log of the saves</param>
    /// <returns>The settings saved</returns>
    private static async Task<M.RuntimeSettings> SaveLoginAsync(
        JellyfinServer server,
        M.SourceUpdate.Jellyfin source,
        Func<Task<JellyfinLogin>> logIn,
        SettingsStore settings,
        SourceApis sources,
        ILogger<SettingsStore> logger)
    {
        JellyfinLogin login = await AskAsync(server.AcceptedCertificate, logIn);
        return await SaveAsync(
            _ => new JellyfinSourceSettings(server, login, ToFolders(source.Libraries)), settings, sources, logger);
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => JellyfinSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override JsonTypeInfo<M.SourceUpdate.Jellyfin> UpdateJson => ApiJsonContext.Relaxed.SourceUpdateJellyfin;

    #endregion

    #region Nested classes

    /// <summary>
    /// A Quick Connect the user has not approved yet
    /// </summary>
    /// <param name="Server">The server</param>
    /// <param name="Source">The source the login saves</param>
    /// <param name="QuickConnect">The Quick Connect, with its secret</param>
    private sealed record StartedQuickConnect(
        JellyfinServer Server, M.SourceUpdate.Jellyfin Source, QuickConnect QuickConnect)
        : StartedLogin(QuickConnect.Code);

    #endregion
}
