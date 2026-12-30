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
/// A Jellyfin server between the server and the API, with a login with the password too. A login saves the source at
/// once, since the server revokes the token before it of the same user.
/// </summary>
public sealed class JellyfinSourceApi : LoginSourceApi<JellyfinSourceSettings, M.SourceUpdate.Jellyfin>
{
    #region Fields

    /// <summary>
    /// The id LuxDSP has among the devices of the servers
    /// </summary>
    private readonly string _deviceId;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the source
    /// </summary>
    /// <param name="providers">The providers of the registered sources</param>
    /// <param name="deviceId">The id LuxDSP has among the devices of the servers</param>
    public JellyfinSourceApi(IEnumerable<ISourceProvider> providers, string deviceId)
        : base(providers, JellyfinAccess.Search)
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
    public override string Address(SourceSettings settings) =>
        ((JellyfinSourceSettings)settings).Server.Address.AbsoluteUri;

    /// <inheritdoc/>
    public override void Map(RouteGroupBuilder session)
    {
        base.Map(session);

        session.MapPost("/settings/jellyfin-login", async (
            HttpContext http, SettingsStore settings, SourceApis sources, ILogger<SettingsStore> logger) =>
        {
            M.JellyfinPasswordLogin request =
                await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.JellyfinPasswordLogin);
            CheckSource(request.Source);
            JellyfinServer server = this.ServerOf(request.Source);
            Credentials credentials =
                new Credentials(request.Credentials.Username, request.Credentials.Password ?? string.Empty);
            // To the end also when the client leaves: the server revokes the token in use all the same
            JellyfinLogin login = await AskAsync(
                server.AcceptedCertificate,
                () => JellyfinAccess.LogInAsync(server, credentials, CancellationToken.None));
            M.RuntimeSettings saved = await SaveAsync(
                SettingsOf(server, login, request.Source), settings, sources, logger);
            return TypedResults.Json(saved, ApiJsonContext.Relaxed.RuntimeSettings);
        });
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override JellyfinSourceSettings KeepLogin(
        M.SourceUpdate.Jellyfin source, JellyfinSourceSettings stored) =>
        SettingsOf(this.ServerOf(source), stored.Login, source);

    /// <inheritdoc/>
    protected override async Task<StartedLogin> StartLoginAsync(
        M.SourceUpdate.Jellyfin source, CancellationToken cancellationToken)
    {
        JellyfinServer server = this.ServerOf(source);
        QuickConnect started = await JellyfinAccess.StartQuickConnectAsync(server, cancellationToken);
        return new StartedLogin(
            new M.LoginCode(started.Code),
            server.AcceptedCertificate,
            // The login goes to the end, as the one with the password
            async token => await JellyfinAccess.IsQuickConnectApprovedAsync(server, started.Secret, token)
                ? SettingsOf(
                    server,
                    await JellyfinAccess.FinishQuickConnectAsync(server, started.Secret, CancellationToken.None),
                    source)
                : null);
    }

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
    /// The settings of a source
    /// </summary>
    /// <param name="server">Its server</param>
    /// <param name="login">The access to it</param>
    /// <param name="source">The source</param>
    /// <returns>The settings</returns>
    private static JellyfinSourceSettings SettingsOf(
        JellyfinServer server, JellyfinLogin login, M.SourceUpdate.Jellyfin source) =>
        new JellyfinSourceSettings(server, login, ToFolders(source.Libraries));

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => JellyfinSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override JsonTypeInfo<M.SourceUpdate.Jellyfin> UpdateJson => ApiJsonContext.Relaxed.SourceUpdateJellyfin;

    #endregion
}
