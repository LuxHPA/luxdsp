using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace LuxDsp.Engine.Players;

/// <summary>
/// The player transport: the control and audio listeners, the handshake of each connection, and the registry the
/// players join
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
    /// The bound control listener, which the transport closes when it stops accepting
    /// </summary>
    private readonly Socket _control;

    /// <summary>
    /// The bound audio listener, which the transport closes when it stops accepting
    /// </summary>
    private readonly Socket _audio;

    /// <summary>
    /// The registry of the connected players
    /// </summary>
    private readonly PlayerRegistry _registry;

    /// <summary>
    /// The time between two heartbeats to a player
    /// </summary>
    private readonly TimeSpan _heartbeatInterval;

    /// <summary>
    /// How long a player may be silent, and a frame may take to write
    /// </summary>
    private readonly TimeSpan _timeout;

    /// <summary>
    /// The log of the transport
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// The transport of the players on <paramref name="control"/> and <paramref name="audio"/>
    /// </summary>
    /// <param name="control">The bound control listener, which the transport closes when it stops accepting</param>
    /// <param name="audio">The bound audio listener, which the transport closes when it stops accepting</param>
    /// <param name="registry">The registry of the connected players</param>
    /// <param name="heartbeatInterval">The time between two heartbeats to a player</param>
    /// <param name="timeout">How long a player may be silent, and a frame may take to write</param>
    /// <param name="logger">The log of the transport</param>
    public PlayerTransport(Socket control, Socket audio, PlayerRegistry registry, TimeSpan heartbeatInterval, TimeSpan timeout, ILogger logger)
    {
        this._control = control;
        this._audio = audio;
        this._registry = registry;
        this._heartbeatInterval = heartbeatInterval;
        this._timeout = timeout;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// A TCP listener bound to <paramref name="endpoint"/>
    /// </summary>
    /// <param name="endpoint">The address to listen on</param>
    /// <exception cref="SocketException">The address cannot be bound</exception>
    public static Socket Listen(IPEndPoint endpoint)
    {
        Socket socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            // An IPv6 wildcard also takes IPv4 connections, as the operating systems do by default
            if (endpoint.AddressFamily == AddressFamily.InterNetworkV6)
                socket.DualMode = true;
            socket.Bind(endpoint);
            socket.Listen(1024);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Accepts player connections on both listeners until <paramref name="shutdown"/>, then disconnects every player
    /// and waits briefly for their connections to end
    /// </summary>
    /// <param name="shutdown">Stops the transport</param>
    /// <exception cref="SocketException">A listener failed; the players are disconnected first</exception>
    public async Task RunAsync(CancellationToken shutdown)
    {
        PlayerSession session = new PlayerSession(this._registry, (ushort)((IPEndPoint)this._audio.LocalEndPoint!).Port, this._heartbeatInterval, this._timeout, this._logger);
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        Connections connections = new Connections(session, stop);

        await Task.WhenAll(this.AcceptAsync(this._control, true, connections), this.AcceptAsync(this._audio, false, connections));
        this._control.Dispose();
        this._audio.Dispose();

        this._registry.Shutdown();
        while (true)
        {
            // A connection that ended while it was being recorded is still listed
            foreach (KeyValuePair<long, Task> connection in connections.Running)
            {
                if (connection.Value.IsCompleted)
                    connections.Running.TryRemove(connection.Key, out _);
            }
            if (connections.Running.IsEmpty)
                break;
            try
            {
                await Task.WhenAny(connections.Running.Values).WaitAsync(s_connectionJoin);
            }
            catch (TimeoutException)
            {
                break;
            }
        }
        if (connections.Failure.Value is SocketException failure)
            throw failure;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Accepts the connections of <paramref name="listener"/> until the stop of <paramref name="connections"/> or the
    /// listener fails; the first failure of either listener is recorded and stops both
    /// </summary>
    /// <param name="listener">The listener</param>
    /// <param name="isControl">The listener takes control connections, otherwise audio ones</param>
    /// <param name="connections">The connections of both listeners</param>
    private async Task AcceptAsync(Socket listener, bool isControl, Connections connections)
    {
        while (true)
        {
            Socket socket;
            try
            {
                socket = await listener.AcceptAsync(connections.Stop.Token);
            }
            catch (OperationCanceledException)
            {
                if (!connections.Stop.IsCancellationRequested)
                    throw;
                return;
            }
            catch (SocketException error)
            {
                connections.Failure.Set(error);
                await connections.Stop.CancelAsync();
                return;
            }
            string peer = socket.RemoteEndPoint?.ToString() ?? "";
            if (!connections.Handshakes.Wait(0))
            {
                LogHandshakeDropped(this._logger, isControl ? "control" : "audio", peer);
                socket.Dispose();
                continue;
            }
            long id = connections.NextId();
            Task connection = this.ServeAsync(id, socket, peer, isControl, new HandshakePermit(connections.Handshakes), connections);
            connections.Running[id] = connection;
            if (connection.IsCompleted)
                connections.Running.TryRemove(id, out _);
        }
    }

    /// <summary>
    /// Runs one connection, logs how it ended and removes it from the running connections
    /// </summary>
    /// <param name="id">The id of the connection</param>
    /// <param name="socket">The connection, disposed at the end</param>
    /// <param name="peer">The address of the peer, for the log</param>
    /// <param name="isControl">The connection is a control one, otherwise an audio one</param>
    /// <param name="permit">The handshake slot of the connection, given back at the end at the latest</param>
    /// <param name="connections">The connections of both listeners</param>
    private async Task ServeAsync(long id, Socket socket, string peer, bool isControl, HandshakePermit permit, Connections connections)
    {
        try
        {
            // The connection runs on its own, so the accept loop never waits for its handshake or its reads
            await Task.Yield();
            if (isControl)
            {
                await connections.Session.ControlAsync(socket, permit, connections.Stop.Token);
            }
            else
            {
                await connections.Session.AudioAsync(socket, permit, connections.Stop.Token);
            }
        }
        catch (PlayerSessionException error)
        {
            LogConnectionEnded(this._logger, isControl ? "control" : "audio", peer, error.Message);
        }
        catch (Exception error)
        {
            // A cancellation by the server stop is a registration interrupted by the shutdown
            if (!(error is OperationCanceledException && connections.Stop.IsCancellationRequested))
                LogConnectionCrashed(this._logger, error);
        }
        finally
        {
            permit.Dispose();
            socket.Dispose();
            connections.Running.TryRemove(id, out _);
        }
    }

    /// <summary>
    /// Logs that a connection was closed because too many are in their handshake
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "dropping player {Kind} handshake: capacity exhausted peer={Peer}")]
    private static partial void LogHandshakeDropped(ILogger logger, string kind, string peer);

    /// <summary>
    /// Logs why a connection ended
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "player {Kind} connection ended with error peer={Peer} error={Error}")]
    private static partial void LogConnectionEnded(ILogger logger, string kind, string peer, string error);

    /// <summary>
    /// Logs that a connection failed with an unexpected exception
    /// </summary>
    [LoggerMessage(Level = LogLevel.Error, Message = "player connection crashed")]
    private static partial void LogConnectionCrashed(ILogger logger, Exception error);

    #endregion

    #region Nested classes

    /// <summary>
    /// The connections of both listeners of one run: the life they share, their handshake slots, the running ones and
    /// the first failure of a listener
    /// </summary>
    private sealed class Connections
    {
        #region Fields

        /// <summary>
        /// The last connection id given
        /// </summary>
        private long _lastId;

        #endregion

        #region Constructor

        /// <summary>
        /// The connections of a run of <paramref name="session"/>, until <paramref name="stop"/>
        /// </summary>
        /// <param name="session">The life of the connections accepted</param>
        /// <param name="stop">Stops both listeners and every connection</param>
        public Connections(PlayerSession session, CancellationTokenSource stop)
        {
            this.Session = session;
            this.Stop = stop;
        }

        #endregion

        #region Public methods

        /// <summary>
        /// The id of a new connection
        /// </summary>
        public long NextId() => Interlocked.Increment(ref this._lastId);

        #endregion

        #region Properties

        /// <summary>
        /// The life of the connections accepted
        /// </summary>
        public PlayerSession Session { get; }

        /// <summary>
        /// Stops both listeners and every connection
        /// </summary>
        public CancellationTokenSource Stop { get; }

        /// <summary>
        /// The slots of the connections in their handshake
        /// </summary>
        public SemaphoreSlim Handshakes { get; } = new SemaphoreSlim(MaxHandshakes, MaxHandshakes);

        /// <summary>
        /// The connections running, by id
        /// </summary>
        public ConcurrentDictionary<long, Task> Running { get; } = new ConcurrentDictionary<long, Task>();

        /// <summary>
        /// The first failure of a listener
        /// </summary>
        public FirstFailure<SocketException> Failure { get; } = new FirstFailure<SocketException>();

        #endregion
    }

    #endregion
}
