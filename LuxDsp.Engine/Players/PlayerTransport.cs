// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Sources;
using System.Collections.Concurrent;
using System.Net.WebSockets;

namespace LuxDsp.Engine.Players;

/// <summary>
/// The player transport: the WebSocket connections of the players while they run, their handshake slots, and their
/// end when the server stops
/// </summary>
public sealed partial class PlayerTransport
{
    #region Constants

    /// <summary>
    /// Connections allowed to be in their handshake at the same time
    /// </summary>
    private const int MaxHandshakes = 64;

    #endregion

    #region Static fields

    /// <summary>
    /// How long the shutdown waits for each connection to end
    /// </summary>
    private static readonly TimeSpan s_connectionJoin = TimeSpan.FromSeconds(5);

    #endregion

    #region Fields

    /// <summary>
    /// The registry of the connected players
    /// </summary>
    private readonly PlayerRegistry _registry;

    /// <summary>
    /// The life of the connections
    /// </summary>
    private readonly PlayerSession _session;

    /// <summary>
    /// The log of the transport
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// The slots of the connections in their handshake
    /// </summary>
    private readonly SemaphoreSlim _handshakes = new SemaphoreSlim(MaxHandshakes, MaxHandshakes);

    /// <summary>
    /// The connections running, by id
    /// </summary>
    private readonly ConcurrentDictionary<long, Task> _running = new ConcurrentDictionary<long, Task>();

    /// <summary>
    /// Ends every connection and refuses new ones once the server stops
    /// </summary>
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();

    /// <summary>
    /// The last connection id given
    /// </summary>
    private long _lastId;

    #endregion

    #region Properties

    /// <summary>
    /// How long the session of a player that lost its connections waits for it to resume
    /// </summary>
    public static TimeSpan SessionGrace { get; } = TimeSpan.FromSeconds(60);

    #endregion

    #region Constructor

    /// <summary>
    /// The transport of the players of <paramref name="registry"/>
    /// </summary>
    /// <param name="registry">The registry of the connected players</param>
    /// <param name="heartbeatInterval">The time between two heartbeats to a player</param>
    /// <param name="timeout">How long a player may be silent, and a frame may take to write</param>
    /// <param name="grace">How long the session of a player that lost its connections waits for it to resume</param>
    /// <param name="logger">The log of the transport</param>
    public PlayerTransport(PlayerRegistry registry, TimeSpan heartbeatInterval, TimeSpan timeout, TimeSpan grace, ILogger logger)
    {
        this._registry = registry;
        this._session = new PlayerSession(registry, heartbeatInterval, timeout, grace, logger);
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Serves one connection of a player: takes a handshake slot, accepts the WebSocket with <paramref name="accept"/>
    /// and runs the connection until it ends. Returns <see langword="false"/> without accepting when too many
    /// connections are in their handshake or the server is stopping.
    /// </summary>
    /// <param name="control">The connection is a control one, otherwise an audio one</param>
    /// <param name="address">The address of the player, as text</param>
    /// <param name="client">Who connects: the home network, or a device logged in through the proxy</param>
    /// <param name="accept">Accepts the WebSocket of the connection</param>
    /// <param name="aborted">Fires when the connection is lost</param>
    /// <returns>Whether the connection was accepted</returns>
    public async Task<bool> ServeAsync(bool control, string address, string client, Func<Task<WebSocket>> accept, CancellationToken aborted)
    {
        if (this._stop.IsCancellationRequested)
            return false;
        if (!this._handshakes.Wait(0))
        {
            this._logger.LogLimited(
                LogLevel.Warning, $"player handshake dropped: capacity exhausted peer={address}",
                $"dropping player {(control ? "control" : "audio")} handshake: capacity exhausted peer={address}");
            return false;
        }
        long id = Interlocked.Increment(ref this._lastId);
        Task connection = this.RunConnectionAsync(id, control, address, client, accept, new HandshakePermit(this._handshakes), aborted);
        this._running[id] = connection;
        if (connection.IsCompleted)
            this._running.TryRemove(id, out _);
        await connection;
        return true;
    }

    /// <summary>
    /// Waits for <paramref name="shutdown"/>, then refuses new connections, disconnects every player and waits
    /// briefly for their connections to end
    /// </summary>
    /// <param name="shutdown">Stops the transport</param>
    public async Task RunAsync(CancellationToken shutdown)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, shutdown).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await this._stop.CancelAsync();

        this._registry.Shutdown();
        while (true)
        {
            // A connection that ended while it was being recorded is still listed
            foreach (KeyValuePair<long, Task> connection in this._running)
            {
                if (connection.Value.IsCompleted)
                    this._running.TryRemove(connection.Key, out _);
            }
            // The connections remove themselves as they end, so the wait takes those still listed at this moment
            Task[] running = [.. this._running.Values];
            if (running.Length == 0)
                break;
            try
            {
                await Task.WhenAny(running).WaitAsync(s_connectionJoin);
            }
            catch (TimeoutException)
            {
                LogConnectionsLeft(this._logger, running.Count(connection => !connection.IsCompleted));
                break;
            }
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Accepts and runs one connection, logs how it ended and removes it from the running connections
    /// </summary>
    /// <param name="id">The id of the connection</param>
    /// <param name="control">The connection is a control one, otherwise an audio one</param>
    /// <param name="address">The address of the player, as text</param>
    /// <param name="client">Who connects: the home network, or a device logged in through the proxy</param>
    /// <param name="accept">Accepts the WebSocket of the connection</param>
    /// <param name="permit">The handshake slot of the connection, given back at the end at the latest</param>
    /// <param name="aborted">Fires when the connection is lost</param>
    private async Task RunConnectionAsync(
        long id,
        bool control,
        string address,
        string client,
        Func<Task<WebSocket>> accept,
        HandshakePermit permit,
        CancellationToken aborted)
    {
        try
        {
            using CancellationTokenSource end = CancellationTokenSource.CreateLinkedTokenSource(this._stop.Token, aborted);
            WebSocket socket;
            try
            {
                socket = await accept();
            }
            catch (IOException error)
            {
                throw PlayerSessionException.Io(error);
            }
            // Closing the stream closes the WebSocket with the peer, within the time the stream gives it
            await using WebSocketStream stream = WebSocketStream.Create(socket, WebSocketMessageType.Binary, ownsWebSocket: true);
            try
            {
                if (control)
                {
                    await this._session.ControlAsync(stream, address, client, permit, end.Token);
                }
                else
                {
                    await this._session.AudioAsync(stream, address, permit, end.Token);
                }
            }
            finally
            {
                // The slot goes back before the close, which waits for the answer of the peer
                permit.Dispose();
            }
        }
        catch (PlayerSessionException error)
        {
            LogConnectionEnded(this._logger, control ? "control" : "audio", address, error.Message);
        }
        catch (Exception error)
        {
            // A cancellation by the server stop or the loss of the connection is a registration interrupted
            if (!(error is OperationCanceledException && (this._stop.IsCancellationRequested || aborted.IsCancellationRequested)))
                LogConnectionCrashed(this._logger, error);
        }
        finally
        {
            permit.Dispose();
            this._running.TryRemove(id, out _);
        }
    }

    /// <summary>
    /// Logs the connections still running when the transport stops waiting for them
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="count">The connections still running</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "player connections still running at shutdown count={Count}")]
    private static partial void LogConnectionsLeft(ILogger logger, int count);

    /// <summary>
    /// Logs why a connection ended
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="kind">The connection, <c>control</c> or <c>audio</c></param>
    /// <param name="peer">The address of the peer</param>
    /// <param name="error">The reason</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "player {Kind} connection ended with error peer={Peer} error={Error}")]
    private static partial void LogConnectionEnded(ILogger logger, string kind, string peer, string error);

    /// <summary>
    /// Logs that a connection failed with an unexpected exception
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The exception</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "player connection crashed")]
    private static partial void LogConnectionCrashed(ILogger logger, Exception error);

    #endregion
}
