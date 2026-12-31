// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;
using LuxHPA.Api.Client;
using LuxHPA.Api.Json;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace LuxDsp.Ui.Services;

/// <summary>
/// Client of the server API, except the session (<see cref="AuthState"/>). Requests carry the session cookie the
/// host's <see cref="HttpClient"/> keeps; those that change state also send the CSRF token. An answer that refuses
/// the session ends it in <see cref="AuthState"/>, which brings the pages back to the login
/// </summary>
public sealed class LuxDspApi : ApiClient
{
    #region Fields

    /// <summary>
    /// The session, which carries the CSRF token and ends when the server refuses it
    /// </summary>
    private readonly AuthState _auth;

    /// <summary>
    /// The settings and the system information, over this client
    /// </summary>
    private readonly SettingsClient _settings;

    /// <summary>
    /// The read of the profile catalog, kept once it succeeds
    /// </summary>
    private Task<ProfileCatalog>? _catalog;

    /// <summary>
    /// The read of the system information, kept once it succeeds
    /// </summary>
    private Task<SystemInfo>? _system;

    /// <summary>
    /// The read of the settings in flight, shared by the calls made meanwhile
    /// </summary>
    private Task<RuntimeSettings>? _settingsReading;

    #endregion

    #region Constructor

    /// <summary>
    /// Builds the client
    /// </summary>
    /// <param name="http">The client of the server API, with its cookies</param>
    /// <param name="auth">The session</param>
    public LuxDspApi(HttpClient http, AuthState auth)
        : base(http, ApiJsonContext.Default.Options)
    {
        this._auth = auth;
        this._settings = new SettingsClient(this);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The public health check
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>Whether the audio engine is ready</returns>
    public Task<HealthResponse> GetHealthAsync(CancellationToken cancellationToken = default) =>
        this.SendAsync<HealthResponse>(HttpMethod.Get, "api/health", null, cancellationToken);

    /// <summary>
    /// What the installation fixed at start; it does not change while the server runs, so it is read once successfully
    /// </summary>
    /// <returns>Version, address, timeouts and engines</returns>
    public Task<SystemInfo> GetSystemAsync()
    {
        return ReadOnceAsync(ref this._system, this._settings.GetSystemAsync);
    }

    /// <summary>
    /// Checks both engines again
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The new check</returns>
    public Task<EngineCheck> VerifyEngineAsync(CancellationToken cancellationToken = default) =>
        this.SendAsync<EngineCheck>(HttpMethod.Post, "api/engine/verify", EmptyObject, cancellationToken);

    /// <summary>
    /// Checks that the server reaches a music source
    /// </summary>
    /// <param name="host">The host of the source, a name or an IP address</param>
    /// <param name="port">The port of its stream</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The result of the check</returns>
    public Task<SourceCheck> CheckSourceAsync(string host, ushort port, CancellationToken cancellationToken = default) =>
        this.SendAsync<SourceCheck>(HttpMethod.Post, "api/settings/source-check", this.Json(new SourceCheckRequest(host, port)), cancellationToken);

    /// <summary>
    /// Reads the profiles of a Roon Core
    /// </summary>
    /// <param name="host">The host of the Core</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The profiles</returns>
    public Task<List<RoonProfile>> GetRoonProfilesAsync(string host, CancellationToken cancellationToken = default) =>
        this.SendAsync<List<RoonProfile>>(HttpMethod.Post, "api/settings/roon-profiles", this.Json(new RoonProfilesRequest(host)), cancellationToken);

    /// <summary>
    /// Reads the music libraries of a server
    /// </summary>
    /// <param name="kind">The kind of the source</param>
    /// <param name="server">The server, saved or not: without a password it is read with the stored access</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The libraries</returns>
    public Task<List<MusicLibrary>> GetMusicLibrariesAsync(
        string kind, SourceUpdate.MusicServer server, CancellationToken cancellationToken = default) =>
        this.SendAsync<List<MusicLibrary>>(
            HttpMethod.Post, $"api/settings/{kind}-libraries", Json(server), cancellationToken);

    /// <summary>
    /// Searches the music servers of a kind on the network of LuxDSP
    /// </summary>
    /// <param name="kind">The kind of the source</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The servers that answered</returns>
    public Task<List<FoundServer>> FindServersAsync(string kind, CancellationToken cancellationToken = default) =>
        this.SendAsync<List<FoundServer>>(
            HttpMethod.Get, $"api/settings/{kind}-servers", null, cancellationToken);

    /// <summary>
    /// Logs in to a Jellyfin server with the password, and saves the source
    /// </summary>
    /// <param name="login">The source and the user</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The settings saved</returns>
    public Task<RuntimeSettings> LogInToJellyfinAsync(
        JellyfinPasswordLogin login, CancellationToken cancellationToken = default) =>
        this.SendAsync<RuntimeSettings>(
            HttpMethod.Post, "api/settings/jellyfin-login", this.Json(login), cancellationToken);

    /// <summary>
    /// Logs in to a server of the Plex account of a login with a code, and saves the source
    /// </summary>
    /// <param name="login">The source and the login</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The settings saved</returns>
    public Task<RuntimeSettings> LogInToPlexAsync(
        PlexServerLogin login, CancellationToken cancellationToken = default) =>
        this.SendAsync<RuntimeSettings>(
            HttpMethod.Post, "api/settings/plex-login", this.Json(login), cancellationToken);

    /// <summary>
    /// Starts a login with a code, which saves the source
    /// </summary>
    /// <param name="kind">The kind of the source</param>
    /// <param name="source">The source</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The code the user approves</returns>
    public Task<LoginCode> StartLoginAsync(
        string kind, SourceUpdate.MusicServer source, CancellationToken cancellationToken = default) =>
        this.SendAsync<LoginCode>(
            HttpMethod.Post, $"api/settings/{kind}-code", Json(source), cancellationToken);

    /// <summary>
    /// What became of a login with a code
    /// </summary>
    /// <param name="kind">The kind of the source</param>
    /// <param name="code">The code</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>
    /// The settings saved, or the servers of the account to choose among, once the code is approved
    /// </returns>
    public Task<LoginOutcome> FinishLoginAsync(
        string kind, LoginCode code, CancellationToken cancellationToken = default) =>
        this.SendAsync<LoginOutcome>(
            HttpMethod.Post, $"api/settings/{kind}-code/login", this.Json(code), cancellationToken);

    /// <summary>
    /// Ends a login with a code the user has not approved
    /// </summary>
    /// <param name="kind">The kind of the source</param>
    /// <param name="code">The code</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes with the request</returns>
    public Task CancelLoginAsync(string kind, LoginCode code, CancellationToken cancellationToken = default) =>
        this.SendAsync(HttpMethod.Post, $"api/settings/{kind}-code/cancel", this.Json(code), cancellationToken);

    /// <summary>
    /// Records that the first-start procedure has been completed
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes with the request</returns>
    public Task CompleteWizardAsync(CancellationToken cancellationToken = default) =>
        this.SendAsync(HttpMethod.Put, "api/setup/wizard", EmptyObject, cancellationToken);

    /// <summary>
    /// The connected players
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The players</returns>
    public Task<List<PlayerStatus>> GetPlayersAsync(CancellationToken cancellationToken = default) =>
        this.SendAsync<List<PlayerStatus>>(HttpMethod.Get, "api/players", null, cancellationToken);

    /// <summary>
    /// The FIR impulses of the library
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The impulses</returns>
    public Task<List<FirImpulse>> GetImpulsesAsync(CancellationToken cancellationToken = default) =>
        this.SendAsync<List<FirImpulse>>(HttpMethod.Get, "api/fir-impulses", null, cancellationToken);

    /// <summary>
    /// Imports a file as a new impulse
    /// </summary>
    /// <param name="name">The name of the impulse</param>
    /// <param name="file">The file</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The impulse</returns>
    public Task<FirImpulse> CreateImpulseAsync(string name, ImpulseFile file, CancellationToken cancellationToken = default) =>
        this.SendAsync<FirImpulse>(HttpMethod.Post, $"api/fir-impulses?{file.Query}&name={Uri.EscapeDataString(name)}", file.Content(), cancellationToken);

    /// <summary>
    /// Imports a file as further variants of an impulse
    /// </summary>
    /// <param name="id">The impulse</param>
    /// <param name="file">The file</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The impulse with its variants</returns>
    public Task<FirImpulse> AddImpulseVariantAsync(string id, ImpulseFile file, CancellationToken cancellationToken = default) =>
        this.SendAsync<FirImpulse>(HttpMethod.Post, $"api/fir-impulses/{Uri.EscapeDataString(id)}/variants?{file.Query}", file.Content(), cancellationToken);

    /// <summary>
    /// Changes fields of an impulse
    /// </summary>
    /// <param name="id">The impulse</param>
    /// <param name="change">The fields to change</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The impulse</returns>
    public Task<FirImpulse> UpdateImpulseAsync(string id, ImpulseUpdate change, CancellationToken cancellationToken = default) =>
        this.SendAsync<FirImpulse>(HttpMethod.Patch, $"api/fir-impulses/{Uri.EscapeDataString(id)}", this.Json(change), cancellationToken);

    /// <summary>
    /// Deletes an impulse with its variants
    /// </summary>
    /// <param name="id">The impulse</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes with the request</returns>
    public Task DeleteImpulseAsync(string id, CancellationToken cancellationToken = default) =>
        this.SendAsync(HttpMethod.Delete, $"api/fir-impulses/{Uri.EscapeDataString(id)}", null, cancellationToken);

    /// <summary>
    /// Deletes a variant of an impulse
    /// </summary>
    /// <param name="id">The impulse</param>
    /// <param name="sampleRateHz">The rate of the variant</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes with the request</returns>
    public Task DeleteImpulseVariantAsync(string id, uint sampleRateHz, CancellationToken cancellationToken = default) =>
        this.SendAsync(HttpMethod.Delete, $"api/fir-impulses/{Uri.EscapeDataString(id)}/variants/{sampleRateHz}", null, cancellationToken);

    /// <summary>
    /// The reference rates the impulse has no variant for
    /// </summary>
    /// <param name="id">The impulse</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The rates</returns>
    public Task<SampleRates> GetMissingRatesAsync(string id, CancellationToken cancellationToken = default) =>
        this.SendAsync<SampleRates>(HttpMethod.Get, $"api/fir-impulses/{Uri.EscapeDataString(id)}/missing-rates", null, cancellationToken);

    /// <summary>
    /// Resamples the impulse to the given rates
    /// </summary>
    /// <param name="id">The impulse</param>
    /// <param name="rates">The rates of the new variants</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The impulse with the new variants</returns>
    public Task<FirImpulse> GenerateVariantsAsync(string id, SampleRates rates, CancellationToken cancellationToken = default) =>
        this.SendAsync<FirImpulse>(HttpMethod.Post, $"api/fir-impulses/{Uri.EscapeDataString(id)}/generate", this.Json(rates), cancellationToken);

    /// <summary>
    /// The frequency response of a variant
    /// </summary>
    /// <param name="id">The impulse</param>
    /// <param name="sampleRateHz">The rate of the variant</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The response</returns>
    public Task<VariantResponse> GetVariantResponseAsync(string id, uint sampleRateHz, CancellationToken cancellationToken = default) =>
        this.SendAsync<VariantResponse>(HttpMethod.Get, $"api/fir-impulses/{Uri.EscapeDataString(id)}/variants/{sampleRateHz}/response", null, cancellationToken);

    /// <summary>
    /// The runtime settings; the calls made while a read is in flight share it
    /// </summary>
    /// <returns>The settings</returns>
    public Task<RuntimeSettings> GetSettingsAsync()
    {
        if (this._settingsReading is null || this._settingsReading.IsCompleted)
            this._settingsReading = this._settings.GetSettingsAsync(CancellationToken.None);
        return this._settingsReading;
    }

    /// <summary>
    /// Saves the runtime settings
    /// </summary>
    /// <param name="settings">The settings, with the revision they were edited from</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The saved settings</returns>
    public Task<RuntimeSettings> UpdateSettingsAsync(SettingsUpdate settings, CancellationToken cancellationToken = default) =>
        this._settings.UpdateSettingsAsync(settings, cancellationToken);

    /// <summary>
    /// The players the server keeps, connected or not
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The players</returns>
    public Task<List<RegisteredPlayer>> GetRegisteredPlayersAsync(CancellationToken cancellationToken = default) =>
        this.SendAsync<List<RegisteredPlayer>>(HttpMethod.Get, "api/registered-players", null, cancellationToken);

    /// <summary>
    /// Removes a player that is not connected, with its settings
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes with the request</returns>
    public Task ForgetPlayerAsync(string playerId, CancellationToken cancellationToken = default) =>
        this.SendAsync(HttpMethod.Delete, $"api/players/{Uri.EscapeDataString(playerId)}", null, cancellationToken);

    /// <summary>
    /// Assigns a profile to a player, or clears the assignment
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="profileId">The profile, or <see langword="null"/></param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The assignment</returns>
    public Task<ProfileAssignmentResponse> AssignProfileAsync(string playerId, string? profileId, CancellationToken cancellationToken = default) =>
        this.SendAsync<ProfileAssignmentResponse>(HttpMethod.Put, $"api/players/{Uri.EscapeDataString(playerId)}/profile", this.Json(new AssignmentRequest(profileId)), cancellationToken);

    /// <summary>
    /// Whether a login through the proxy is possible, and the devices that keep a refresh token
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The remote access</returns>
    public Task<RemoteAccess> GetRemoteAccessAsync(CancellationToken cancellationToken = default) =>
        this.SendAsync<RemoteAccess>(HttpMethod.Get, "api/remote-access", null, cancellationToken);

    /// <summary>
    /// Sets the password of the remote access, which signs out every device; from the home network only
    /// </summary>
    /// <param name="update">The new password</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes with the request</returns>
    public Task SetRemotePasswordAsync(PasswordUpdate update, CancellationToken cancellationToken = default) =>
        this.SendAsync(HttpMethod.Put, "api/remote-access/password", this.Json(update), cancellationToken);

    /// <summary>
    /// A new secret of the second factor, not saved until <see cref="EnableTotpAsync"/> confirms it
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The secret, its URI and its QR code</returns>
    public Task<TotpSetup> NewTotpAsync(CancellationToken cancellationToken = default) =>
        this.SendAsync<TotpSetup>(HttpMethod.Post, "api/remote-access/totp", EmptyObject, cancellationToken);

    /// <summary>
    /// Sets the secret of the second factor once a code of the authenticator confirms it
    /// </summary>
    /// <param name="activation">The secret and the code</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes with the request</returns>
    public Task EnableTotpAsync(TotpActivation activation, CancellationToken cancellationToken = default) =>
        this.SendAsync(HttpMethod.Put, "api/remote-access/totp", this.Json(activation), cancellationToken);

    /// <summary>
    /// Removes the second factor
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes with the request</returns>
    public Task DisableTotpAsync(CancellationToken cancellationToken = default) =>
        this.SendAsync(HttpMethod.Delete, "api/remote-access/totp", null, cancellationToken);

    /// <summary>
    /// Reopens the login through the proxy that too many wrong passwords or codes closed; from the home network only
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes with the request</returns>
    public Task ReopenRemoteLoginAsync(CancellationToken cancellationToken = default) =>
        this.SendAsync(HttpMethod.Post, "api/remote-access/reopen", EmptyObject, cancellationToken);

    /// <summary>
    /// Revokes a device, or all of them, with its refresh token and its sessions
    /// </summary>
    /// <param name="deviceId">The device; <see langword="null"/> for all</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes with the request</returns>
    public Task RevokeDevicesAsync(string? deviceId, CancellationToken cancellationToken = default) =>
        this.SendAsync(
            HttpMethod.Delete,
            deviceId is null ? "api/remote-access/devices" : $"api/remote-access/devices/{Uri.EscapeDataString(deviceId)}",
            null,
            cancellationToken);

    /// <summary>
    /// The state, the name and the saved output configuration of a player, with the devices it lists and the choices
    /// of the configuration while it is connected
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The output configuration</returns>
    public Task<OutputConfigView> GetOutputConfigAsync(string playerId, CancellationToken cancellationToken = default) =>
        this.SendAsync<OutputConfigView>(HttpMethod.Get, $"api/players/{Uri.EscapeDataString(playerId)}/output-config", null, cancellationToken);

    /// <summary>
    /// Checks a name and an output configuration against the player without saving them
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="draft">The name and the configuration</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The configuration with its choices and its issues</returns>
    public Task<OutputConfigView> CheckOutputConfigAsync(string playerId, OutputConfigDraft draft, CancellationToken cancellationToken = default) =>
        this.SendAsync<OutputConfigView>(HttpMethod.Post, $"api/players/{Uri.EscapeDataString(playerId)}/output-config/check", this.Json(draft), cancellationToken);

    /// <summary>
    /// Sends a name and an output configuration to the player, which applies them, and saves them
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="draft">The name and the configuration</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The saved configuration, with the state the answer of the player left</returns>
    public Task<OutputConfigView> SaveOutputConfigAsync(string playerId, OutputConfigDraft draft, CancellationToken cancellationToken = default) =>
        this.SendAsync<OutputConfigView>(HttpMethod.Put, $"api/players/{Uri.EscapeDataString(playerId)}/output-config", this.Json(draft), cancellationToken);

    /// <summary>
    /// The saved conversion of a player and its options
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The conversion</returns>
    public Task<ConversionView> GetConversionAsync(string playerId, CancellationToken cancellationToken = default) =>
        this.SendAsync<ConversionView>(HttpMethod.Get, $"api/players/{Uri.EscapeDataString(playerId)}/conversion", null, cancellationToken);

    /// <summary>
    /// Checks a conversion against the player without saving it
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="conversion">The conversion</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The conversion with its issues</returns>
    public Task<ConversionView> CheckConversionAsync(string playerId, PlayerConversion conversion, CancellationToken cancellationToken = default) =>
        this.SendAsync<ConversionView>(HttpMethod.Post, $"api/players/{Uri.EscapeDataString(playerId)}/conversion/check", this.Json(conversion), cancellationToken);

    /// <summary>
    /// Saves the conversion of a player
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="conversion">The conversion</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The saved conversion</returns>
    public Task<ConversionView> SaveConversionAsync(string playerId, PlayerConversion conversion, CancellationToken cancellationToken = default) =>
        this.SendAsync<ConversionView>(HttpMethod.Put, $"api/players/{Uri.EscapeDataString(playerId)}/conversion", this.Json(conversion), cancellationToken);

    /// <summary>
    /// Server log lines after the <paramref name="after"/> sequence, the oldest of them or with
    /// <paramref name="newest"/> the newest; <c>0</c> starts from the oldest line kept
    /// </summary>
    /// <param name="after">The sequence the lines follow</param>
    /// <param name="limit">At most this many lines</param>
    /// <param name="level">Only lines at this level or above</param>
    /// <param name="player">Only lines of this player</param>
    /// <param name="newest">The newest lines instead of the oldest</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The lines</returns>
    public Task<ServerLogPage> GetServerLogsAsync(string after, int limit, ServerLogLevel? level = null, string? player = null, bool newest = false, CancellationToken cancellationToken = default)
    {
        string query = $"after={Uri.EscapeDataString(after)}&limit={limit}";
        if (level.HasValue)
            query += $"&level={SnakeCaseEnumConverter<ServerLogLevel>.Name(level.Value)}";
        if (!string.IsNullOrEmpty(player))
            query += $"&player={Uri.EscapeDataString(player)}";
        if (newest)
            query += "&newest=true";
        return this.SendAsync<ServerLogPage>(HttpMethod.Get, $"api/logs?{query}", null, cancellationToken);
    }

    /// <summary>
    /// The level of the server log
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The level, absent when set at the start of the server</returns>
    public Task<LogLevelView> GetServerLogLevelAsync(CancellationToken cancellationToken = default) =>
        this.SendAsync<LogLevelView>(HttpMethod.Get, "api/log-level", null, cancellationToken);

    /// <summary>
    /// Sets the level of the server log
    /// </summary>
    /// <param name="level">The level</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The level set</returns>
    public Task<LogLevelView> SetServerLogLevelAsync(ServerLogLevel level, CancellationToken cancellationToken = default) =>
        this.SendAsync<LogLevelView>(HttpMethod.Put, "api/log-level", this.Json(new LogLevelChange(level)), cancellationToken);

    /// <summary>
    /// The log lines the server keeps of a player after the <paramref name="after"/> sequence, the oldest of them or
    /// with <paramref name="newest"/> the newest; <c>0</c> starts from the oldest line kept
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="after">The sequence the lines follow</param>
    /// <param name="limit">At most this many lines</param>
    /// <param name="newest">The newest lines instead of the oldest</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The lines</returns>
    public Task<PlayerLogPage> GetPlayerLogsAsync(string playerId, string after, int limit, bool newest = false, CancellationToken cancellationToken = default) =>
        this.SendAsync<PlayerLogPage>(
            HttpMethod.Get,
            $"api/players/{Uri.EscapeDataString(playerId)}/logs?after={Uri.EscapeDataString(after)}&limit={limit}{(newest ? "&newest=true" : string.Empty)}",
            null,
            cancellationToken);

    /// <summary>
    /// The log level saved for a player
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The saved level</returns>
    public Task<PlayerLogLevelView> GetPlayerLogLevelAsync(string playerId, CancellationToken cancellationToken = default) =>
        this.SendAsync<PlayerLogLevelView>(HttpMethod.Get, $"api/players/{Uri.EscapeDataString(playerId)}/log-level", null, cancellationToken);

    /// <summary>
    /// Saves the log level of a player, which it runs at at once when connected and at each connection
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="level">The level</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The saved level</returns>
    public Task<PlayerLogLevelView> SetPlayerLogLevelAsync(string playerId, PlayerLogLevel level, CancellationToken cancellationToken = default) =>
        this.SendAsync<PlayerLogLevelView>(HttpMethod.Put, $"api/players/{Uri.EscapeDataString(playerId)}/log-level", this.Json(new PlayerLogLevelChange(level)), cancellationToken);

    /// <summary>
    /// Whether the music server hides the zone of a player from its other apps
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The zone</returns>
    public Task<PrivateZoneView> GetPrivateZoneAsync(string playerId, CancellationToken cancellationToken = default) =>
        this.SendAsync<PrivateZoneView>(HttpMethod.Get, $"api/players/{Uri.EscapeDataString(playerId)}/private-zone", null, cancellationToken);

    /// <summary>
    /// Makes the zone of a connected player private or not, which stops its playback
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="isPrivate">Whether to make it private</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The zone</returns>
    public Task<PrivateZoneView> SetPrivateZoneAsync(string playerId, bool isPrivate, CancellationToken cancellationToken = default) =>
        this.SendAsync<PrivateZoneView>(HttpMethod.Put, $"api/players/{Uri.EscapeDataString(playerId)}/private-zone", this.Json(new PrivateZoneChange(isPrivate)), cancellationToken);

    /// <summary>
    /// The catalog of the profile elements; it is fixed while the server runs, so it is read once successfully
    /// </summary>
    /// <returns>The catalog</returns>
    public Task<ProfileCatalog> GetProfileCatalogAsync()
    {
        return ReadOnceAsync(
            ref this._catalog,
            token => this.SendAsync<ProfileCatalog>(HttpMethod.Get, "api/profiles/catalog", null, token));
    }

    /// <summary>
    /// The saved profiles with their players
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The profiles</returns>
    public Task<List<ProfileListing>> GetProfilesAsync(CancellationToken cancellationToken = default) =>
        this.SendAsync<List<ProfileListing>>(HttpMethod.Get, "api/profiles", null, cancellationToken);

    /// <summary>
    /// A saved profile
    /// </summary>
    /// <param name="id">The profile</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The profile</returns>
    public Task<AudioProfile> GetProfileAsync(string id, CancellationToken cancellationToken = default) =>
        this.SendAsync<AudioProfile>(HttpMethod.Get, $"api/profiles/{Uri.EscapeDataString(id)}", null, cancellationToken);

    /// <summary>
    /// The document of a profile as a file to export
    /// </summary>
    /// <param name="id">The profile</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The document</returns>
    public Task<ProfileDocument> ExportProfileAsync(string id, CancellationToken cancellationToken = default) =>
        this.SendAsync<ProfileDocument>(HttpMethod.Get, $"api/profiles/{Uri.EscapeDataString(id)}/export", null, cancellationToken);

    /// <summary>
    /// Deletes a profile
    /// </summary>
    /// <param name="id">The profile</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes with the request</returns>
    public Task DeleteProfileAsync(string id, CancellationToken cancellationToken = default) =>
        this.SendAsync(HttpMethod.Delete, $"api/profiles/{Uri.EscapeDataString(id)}", null, cancellationToken);

    /// <summary>
    /// Creates a profile when <paramref name="profile"/> is <see langword="null"/>, otherwise updates it at its current revision
    /// </summary>
    /// <param name="document">The document</param>
    /// <param name="profile">The saved profile the document was edited from</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The saved profile</returns>
    public Task<AudioProfile> SaveProfileAsync(ProfileDocument document, AudioProfile? profile, CancellationToken cancellationToken = default) =>
        profile is null
            ? this.SendAsync<AudioProfile>(HttpMethod.Post, "api/profiles", this.Json(document), cancellationToken)
            : this.SendAsync<AudioProfile>(HttpMethod.Put, $"api/profiles/{Uri.EscapeDataString(profile.Id)}", this.Json(new ProfileUpdate(profile.Revision, document)), cancellationToken);

    /// <summary>
    /// Reads a profile file without saving it
    /// </summary>
    /// <param name="json">The text of the file</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The document and whether it would save</returns>
    public Task<ProfileImportPreview> PreviewProfileImportAsync(string json, CancellationToken cancellationToken = default) =>
        this.SendAsync<ProfileImportPreview>(HttpMethod.Post, "api/profiles/import-preview", new StringContent(json, new MediaTypeHeaderValue("application/json")), cancellationToken);

    /// <summary>
    /// Computes the frequency response of a document, or of one of its elements
    /// </summary>
    /// <param name="request">The document, what the response covers, the id of the request and the analysis rate</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The response</returns>
    public Task<ProfileResponse> GetProfileResponseAsync(ResponseRequest request, CancellationToken cancellationToken = default) =>
        this.SendAsync<ProfileResponse>(HttpMethod.Post, "api/profiles/response", this.Json(request), cancellationToken);

    #endregion

    #region Protected methods

    /// <summary>
    /// Ends the session the server refused
    /// </summary>
    /// <param name="refused">Unused: the session is the one of <see cref="AuthState"/></param>
    /// <param name="cancellationToken">Unused: the session ends at once</param>
    /// <returns>False: the pages open the next session as they start again</returns>
    protected override Task<bool> RenewAsync(AuthSession? refused, CancellationToken cancellationToken)
    {
        this._auth.ClearSession();
        return Task.FromResult(false);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A read of a value fixed while the server runs, kept in <paramref name="cache"/> once started; a read that failed
    /// is not kept, so the next call reads again
    /// </summary>
    /// <typeparam name="T">The model of the answer</typeparam>
    /// <param name="cache">The field that keeps the read</param>
    /// <param name="read">Reads the value</param>
    /// <returns>The read</returns>
    private static Task<T> ReadOnceAsync<T>(ref Task<T>? cache, Func<CancellationToken, Task<T>> read)
    {
        if (cache is null || cache.IsFaulted || cache.IsCanceled)
            cache = read(CancellationToken.None);
        return cache;
    }

    /// <summary>
    /// The JSON body of a music server, without its kind, which the address of the request tells
    /// </summary>
    /// <param name="server">The server</param>
    /// <returns>The body</returns>
    private static JsonContent Json(SourceUpdate.MusicServer server) =>
        JsonContent.Create(server, ApiJsonContext.Default.Options.GetTypeInfo(server.GetType()));

    #endregion

    #region Properties

    /// <inheritdoc/>
    protected override string? CsrfToken => this._auth.CsrfToken;

    /// <summary>
    /// The body <c>{}</c> of the requests that change state without data
    /// </summary>
    private static StringContent EmptyObject => new StringContent("{}", new MediaTypeHeaderValue("application/json"));

    #endregion
}
