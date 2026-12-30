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
    /// The identity of LuxDSP in the Core
    /// </summary>
    private static readonly Guid s_id = new Guid("5b7c1c1e-6f0b-4b52-9a53-0d8f6f4f2a10");

    /// <summary>
    /// How long the name of the Core may take to resolve
    /// </summary>
    private static readonly TimeSpan s_resolveTimeout = TimeSpan.FromSeconds(10);

    #endregion

    #region Fields

    /// <summary>
    /// The host of the Core
    /// </summary>
    private readonly string _host;

    /// <summary>
    /// The curve of the volumes the Core sets
    /// </summary>
    private readonly VolumeCurve _volumeCurve;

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
    private readonly ConcurrentDictionary<string, RaatDeviceState> _states = new ConcurrentDictionary<string, RaatDeviceState>();

    /// <summary>
    /// Guards the endpoint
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
    /// <param name="host">The host of the Core</param>
    /// <param name="volumeCurve">The curve of the volumes the Core sets</param>
    /// <param name="owner">Free when no server has an endpoint open</param>
    /// <param name="logger">The logger</param>
    internal RaatServer(string host, VolumeCurve volumeCurve, SemaphoreSlim owner, ILogger logger)
    {
        this._host = host;
        this._volumeCurve = volumeCurve;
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
            RaatSession session = new RaatSession(
                player,
                this._states.GetOrAdd(player.Id, _ => new RaatDeviceState()),
                this._volumeCurve,
                this._endpoint,
                this._logger);
            this._endpoint.Add(session);
            return new Session(session, session);
        }
        finally
        {
            this._gate.Release();
        }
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
                Id = s_id,
                MachineId = s_id,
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
