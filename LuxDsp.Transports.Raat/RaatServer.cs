// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Sources;
using LuxHPA.RoonBroker.Raat;
using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Reflection;

namespace LuxDsp.Transports.Raat;

/// <summary>
/// The players of LuxDSP as audio devices of one Core
/// </summary>
public sealed partial class RaatServer : IAsyncDisposable
{
    #region Static fields

    /// <summary>
    /// How long the name of the Core may take to resolve
    /// </summary>
    private static readonly TimeSpan s_resolveTimeout = TimeSpan.FromSeconds(10);

    #endregion

    #region Fields

    /// <summary>
    /// The identity of LuxDSP in the Core
    /// </summary>
    private readonly Guid _id;

    /// <summary>
    /// The host of the Core
    /// </summary>
    private readonly string _host;

    /// <summary>
    /// The curve of the volumes the Core sets
    /// </summary>
    private readonly VolumeCurve _volumeCurve;

    /// <summary>
    /// Where the devices are kept
    /// </summary>
    private readonly IRaatDeviceRecords _devices;

    /// <summary>
    /// Free when no server has an endpoint open
    /// </summary>
    private readonly SemaphoreSlim _owner;

    /// <summary>
    /// The logger
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// What each player keeps between its sessions, by player id
    /// </summary>
    private readonly Dictionary<string, RaatDeviceState> _states = new Dictionary<string, RaatDeviceState>();

    /// <summary>
    /// The last session of each player, by player id
    /// </summary>
    private readonly ConcurrentDictionary<string, RaatSession> _sessions = new ConcurrentDictionary<string, RaatSession>();

    /// <summary>
    /// Guards the endpoint and the states
    /// </summary>
    private readonly SemaphoreSlim _gate = new SemaphoreSlim(1);

    /// <summary>
    /// Cancelled by the disposal, for a connection that still waits
    /// </summary>
    private readonly CancellationTokenSource _disposed = new CancellationTokenSource();

    /// <summary>
    /// The endpoint, from the first player on
    /// </summary>
    private RaatEndpoint? _endpoint;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the server without opening its endpoint
    /// </summary>
    /// <param name="id">The identity of LuxDSP in the Core</param>
    /// <param name="host">The host of the Core</param>
    /// <param name="volumeCurve">The curve of the volumes the Core sets</param>
    /// <param name="devices">Where the devices are kept</param>
    /// <param name="owner">Free when no server has an endpoint open</param>
    /// <param name="logger">The logger</param>
    internal RaatServer(Guid id, string host, VolumeCurve volumeCurve, IRaatDeviceRecords devices, SemaphoreSlim owner, ILogger logger)
    {
        this._id = id;
        this._host = host;
        this._volumeCurve = volumeCurve;
        this._devices = devices;
        this._owner = owner;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Shows a player to the Core. The session lasts until the engine closes it, whether or not the Core is connected.
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="cancellation">Abandons the connection</param>
    /// <returns>The session of the player</returns>
    public async Task<Session> ConnectAsync(PlayerIdentity player, CancellationToken cancellation)
    {
        using CancellationTokenSource abandoned = CancellationTokenSource.CreateLinkedTokenSource(cancellation, this._disposed.Token);
        await this._gate.WaitAsync(abandoned.Token);
        try
        {
            abandoned.Token.ThrowIfCancellationRequested();
            this._endpoint ??= await this.OpenAsync(abandoned.Token);
            if (!this._states.TryGetValue(player.Id, out RaatDeviceState? state))
            {
                state = new RaatDeviceState(player.Id, await this._devices.ReadConfigurationAsync(player.Id, abandoned.Token), this._devices, this._logger);
                this._states.Add(player.Id, state);
            }

            RaatSession session = new RaatSession(player, state, this._volumeCurve, this._endpoint, this._logger);
            this._endpoint.Add(session);
            this._sessions[player.Id] = session;
            return new Session(session, session, session);
        }
        finally
        {
            this._gate.Release();
        }
    }

    /// <summary>
    /// Reads whether the zone of a player is private
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <returns>Whether it is; <see langword="null"/> while the player has no session</returns>
    public bool? IsPrivate(string playerId) => this._sessions.GetValueOrDefault(playerId)?.IsPrivate;

    /// <summary>
    /// Makes the zone of a player private or not. A change stops its playback.
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="isPrivate">Whether to make it private</param>
    /// <returns><see langword="false"/> while the player has no session</returns>
    public bool SetPrivate(string playerId, bool isPrivate) =>
        this._sessions.TryGetValue(playerId, out RaatSession? session) && session.SetPrivate(isPrivate);

    /// <summary>
    /// Gives a player the settings of its first activation: the zone of one that configures its own output is private,
    /// since such a player is a personal device
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    public void SetDefaults(string playerId)
    {
        if (this._sessions.TryGetValue(playerId, out RaatSession? session) && session.SelfConfigured)
            session.SetPrivate(true);
    }

    /// <summary>
    /// Takes the players away from the Core
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await this._disposed.CancelAsync();
        await this._gate.WaitAsync();
        try
        {
            if (this._endpoint is null)
                return;

            this._endpoint.Dispose();
            this._endpoint = null;
            // Before the next server reads them
            foreach (RaatDeviceState state in this._states.Values)
                await state.DisposeAsync();
            this._owner.Release();
        }
        finally
        {
            this._gate.Release();
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Opens the endpoint, once the one of the server before is closed
    /// </summary>
    /// <param name="cancellation">Abandons the wait</param>
    /// <returns>The endpoint</returns>
    private async Task<RaatEndpoint> OpenAsync(CancellationToken cancellation)
    {
        await this._owner.WaitAsync(cancellation);
        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(s_resolveTimeout);
            return new RaatEndpoint(new RaatEndpointSettings
            {
                Core = await HostAddress.ResolveAsync(this._host, timeout.Token),
                Id = this._id,
                MachineId = this._id,
                MachineName = Environment.MachineName,
                Vendor = "Lux High Precision Audio",
                Model = "LuxDSP",
                Version = Assembly.GetExecutingAssembly().GetName().Version!.ToString(3),
                Log = this.Log,
            });
        }
        catch
        {
            this._owner.Release();
            throw;
        }
    }

    /// <summary>
    /// Logs what the endpoint reports
    /// </summary>
    /// <param name="level">The level of the endpoint</param>
    /// <param name="message">The message</param>
    private void Log(EventLevel level, string message) => LogEndpoint(
        this._logger,
        level switch
        {
            EventLevel.Critical or EventLevel.Error => LogLevel.Error,
            EventLevel.Warning => LogLevel.Warning,
            EventLevel.Informational => LogLevel.Information,
            _ => LogLevel.Debug,
        },
        message);

    /// <summary>
    /// A message of the endpoint
    /// </summary>
    [LoggerMessage(Message = "RAAT endpoint: {Message}")]
    private static partial void LogEndpoint(ILogger logger, LogLevel level, string message);

    #endregion
}
