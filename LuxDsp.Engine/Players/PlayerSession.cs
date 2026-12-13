using Microsoft.Extensions.Logging;
using LuxHPA.Protocol;
using LuxHPA.Protocol.Framing;
using LuxHPA.Protocol.Messages;
using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace LuxDsp.Engine.Players;

/// <summary>
/// Why a player connection ended
/// </summary>
internal sealed class PlayerSessionException : Exception
{
    #region Constructor

    /// <summary>
    /// The end of a connection described by <paramref name="message"/>, caused by <paramref name="inner"/> if given
    /// </summary>
    /// <param name="message">What ended the connection</param>
    /// <param name="inner">The failure that caused it</param>
    private PlayerSessionException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The socket failed
    /// </summary>
    /// <param name="error">The failure of the socket</param>
    public static PlayerSessionException Io(Exception error) => new PlayerSessionException($"I/O error: {error.Message}", error);

    /// <summary>
    /// The frames broke the protocol
    /// </summary>
    /// <param name="error">The violation</param>
    public static PlayerSessionException Protocol(ProtocolException error) => new PlayerSessionException($"protocol error: {error.Message}", error);

    /// <summary>
    /// A message the session does not accept at this point
    /// </summary>
    public static PlayerSessionException InvalidControl() => new PlayerSessionException("protocol error: control JSON is invalid or non-canonical");

    /// <summary>
    /// The peer closed the connection
    /// </summary>
    public static PlayerSessionException Closed() => new PlayerSessionException("connection closed");

    /// <summary>
    /// The peer was silent, or a write did not complete, in time
    /// </summary>
    public static PlayerSessionException Timeout() => new PlayerSessionException("connection timed out");

    /// <summary>
    /// The handshake was refused and the player was sent a <c>Reject</c>
    /// </summary>
    public static PlayerSessionException Rejected() => new PlayerSessionException("connection rejected");

    /// <summary>
    /// The bounded queue towards the player's writer is full
    /// </summary>
    public static PlayerSessionException QueueFull() => new PlayerSessionException("bounded writer queue is full");

    #endregion
}

/// <summary>
/// A slot of the connections in their handshake, given back once
/// </summary>
internal sealed class HandshakePermit : IDisposable
{
    #region Fields

    /// <summary>
    /// The slots
    /// </summary>
    private readonly SemaphoreSlim _slots;

    /// <summary>
    /// 1 once the slot is given back
    /// </summary>
    private int _released;

    #endregion

    #region Constructor

    /// <summary>
    /// A slot taken from <paramref name="slots"/>
    /// </summary>
    /// <param name="slots">The slots</param>
    public HandshakePermit(SemaphoreSlim slots)
    {
        this._slots = slots;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Gives the slot back, the first time only
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref this._released, 1) == 0)
            this._slots.Release();
    }

    #endregion
}

/// <summary>
/// The life of a player's control and audio connections: handshake, registration, heartbeat and teardown
/// </summary>
internal sealed partial class PlayerSession
{
    #region Fields

    /// <summary>
    /// The registry the players join
    /// </summary>
    private readonly PlayerRegistry _registry;

    /// <summary>
    /// The port of the audio listener, sent in <c>Welcome</c>
    /// </summary>
    private readonly ushort _audioPort;

    /// <summary>
    /// The time between two heartbeats
    /// </summary>
    private readonly TimeSpan _heartbeatInterval;

    /// <summary>
    /// How long a player may be silent, and a frame may take to write
    /// </summary>
    private readonly TimeSpan _timeout;

    /// <summary>
    /// The log of the connections
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// The connections of the players of <paramref name="registry"/>
    /// </summary>
    /// <param name="registry">The registry the players join</param>
    /// <param name="audioPort">The port of the audio listener, sent in <c>Welcome</c></param>
    /// <param name="heartbeatInterval">The time between two heartbeats</param>
    /// <param name="timeout">How long a player may be silent, and a frame may take to write</param>
    /// <param name="logger">The log of the connections</param>
    public PlayerSession(PlayerRegistry registry, ushort audioPort, TimeSpan heartbeatInterval, TimeSpan timeout, ILogger logger)
    {
        this._registry = registry;
        this._audioPort = audioPort;
        this._heartbeatInterval = heartbeatInterval;
        this._timeout = timeout;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Runs a control connection: expects <c>Hello</c> with the protocol version of the server, registers the player,
    /// sends <c>Welcome</c>, then relays its messages to the registry and sends heartbeats until the connection ends.
    /// A player of another protocol version is refused and recorded in the registry.
    /// </summary>
    /// <param name="socket">The connection</param>
    /// <param name="permit">The handshake slot of the connection, given back once the player is registered</param>
    /// <param name="shutdown">Stops the server</param>
    /// <exception cref="PlayerSessionException">Why the connection ended, unless it was closed by the server</exception>
    public async Task ControlAsync(Socket socket, HandshakePermit permit, CancellationToken shutdown)
    {
        string address = PeerAddressOf(socket);
        await using NetworkStream stream = new NetworkStream(socket, ownsSocket: false);
        PipeReader input = PipeReader.Create(stream);
        PipeWriter output = PipeWriter.Create(stream);
        try
        {
            FrameReader reader = new FrameReader(input, hello: true);
            FrameWriter frames = new FrameWriter();
            DecodedFrame? first = await this.HandshakeAsync(reader, frames, output, "invalid control handshake", "control handshake timed out", true, shutdown);
            if (first is null)
                return;
            if (first.Value.OtherVersion is HelloPreview otherVersion)
            {
                RejectedPlayer rejected = RejectedPlayer.Of(otherVersion);
                LogProtocolVersionRejected(this._logger, rejected.Id, rejected.Reason);
                // A player without a valid id cannot be told apart in the list of the refused players
                if (rejected.Id.Length > 0)
                    this._registry.RecordRejected(rejected);
                await this.RejectAsync(frames, output, RejectCode.ProtocolVersionMismatch, rejected.Reason, shutdown);
                throw PlayerSessionException.Rejected();
            }
            if (first.Value.Control is not ControlMessage.Hello hello)
            {
                await this.RejectAsync(frames, output, RejectCode.ProtocolViolation, "Hello must be the first control message", shutdown);
                throw PlayerSessionException.Rejected();
            }

            ControlLease lease;
            try
            {
                lease = await this._registry.ReserveControlAsync(
                    new HelloData(hello.PlayerId, hello.Name, hello.Info, hello.Capabilities, hello.PlayerJiffies, address),
                    shutdown);
            }
            catch (RegistrationException error)
            {
                LogRegistrationRejected(this._logger, error.Message);
                await this.RejectAsync(frames, output, error.Code, error.ClientMessage, shutdown);
                throw PlayerSessionException.Rejected();
            }
            permit.Dispose();

            ControlMessage.Welcome welcome = new ControlMessage.Welcome
            {
                Session = lease.Session,
                AudioToken = lease.AudioToken,
                AudioPort = this._audioPort,
                HeartbeatIntervalMs = (uint)this._heartbeatInterval.TotalMilliseconds,
                TimeoutMs = (uint)this._timeout.TotalMilliseconds,
                ProtocolVersion = ProtocolVersion.Current,
            };
            if (!lease.Control.TryWrite(welcome))
            {
                this._registry.DisconnectIfGeneration(lease.PlayerId, lease.Generation);
                throw PlayerSessionException.QueueFull();
            }
            await this.RelayControlAsync(lease, reader, frames, output, socket, shutdown);
        }
        finally
        {
            // The buffers of the pipes go back to the pool; output never written is dropped
            await input.CompleteAsync();
            await output.CompleteAsync(PlayerSessionException.Closed());
        }
    }

    /// <summary>
    /// Runs an audio connection: expects <c>AttachAudio</c> with the token of a registered session, then writes the
    /// session's audio until the connection ends. The player sends nothing more on it.
    /// </summary>
    /// <param name="socket">The connection</param>
    /// <param name="permit">The handshake slot of the connection, given back once the connection is attached</param>
    /// <param name="shutdown">Stops the server</param>
    /// <exception cref="PlayerSessionException">Why the connection ended, unless it was closed by the server</exception>
    public async Task AudioAsync(Socket socket, HandshakePermit permit, CancellationToken shutdown)
    {
        string address = PeerAddressOf(socket);
        await using NetworkStream stream = new NetworkStream(socket, ownsSocket: false);
        PipeReader input = PipeReader.Create(stream);
        PipeWriter output = PipeWriter.Create(stream);
        try
        {
            FrameReader reader = new FrameReader(input);
            FrameWriter frames = new FrameWriter();
            DecodedFrame? first = await this.HandshakeAsync(reader, frames, output, "invalid audio handshake", "audio handshake timed out", false, shutdown);
            if (first is null)
                return;
            if (first.Value.Control is not ControlMessage.AttachAudio attach)
            {
                await this.RejectAsync(frames, output, RejectCode.ProtocolViolation, "AttachAudio must be the first audio-channel message", shutdown);
                throw PlayerSessionException.Rejected();
            }

            AudioQueue audio = new AudioQueue();
            try
            {
                if (!this._registry.TryAttachAudio(attach.Session, attach.AudioToken, audio, address, out AudioLease? lease, out AttachError refused))
                {
                    LogAttachRejected(this._logger, refused);
                    RejectCode code = refused == AttachError.InvalidToken ? RejectCode.InvalidAudioToken : RejectCode.ServerBusy;
                    await this.RejectAsync(frames, output, code, "audio channel could not be attached", shutdown);
                    throw PlayerSessionException.Rejected();
                }
                permit.Dispose();
                await this.RelayAudioAsync(lease, audio, reader, frames, output, socket, shutdown);
            }
            finally
            {
                // Every block still queued goes back to the pool
                audio.Close();
                audio.Drain();
            }
        }
        finally
        {
            // The buffers of the pipes go back to the pool; output never written is dropped
            await input.CompleteAsync();
            await output.CompleteAsync(PlayerSessionException.Closed());
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Relays the messages of a registered player to the registry, while its writer and its heartbeat run, until the
    /// connection ends; the player is then removed
    /// </summary>
    /// <param name="lease">What the control connection of the player holds</param>
    /// <param name="reader">The frames from the player</param>
    /// <param name="frames">The encoder of the frames towards the player</param>
    /// <param name="output">The output towards the player</param>
    /// <param name="socket">The connection</param>
    /// <param name="shutdown">Stops the server</param>
    /// <exception cref="PlayerSessionException">Why the connection ended, unless it was closed by the server</exception>
    private async Task RelayControlAsync(ControlLease lease, FrameReader reader, FrameWriter frames, PipeWriter output, Socket socket, CancellationToken shutdown)
    {
        // The first failure of the reader, the writer or the heartbeat ends the connection
        using CancellationTokenSource end = CancellationTokenSource.CreateLinkedTokenSource(shutdown, lease.Cancel);
        FirstFailure<PlayerSessionException> failure = new FirstFailure<PlayerSessionException>();
        StrongBox<long> lastSeen = new StrongBox<long>(Stopwatch.GetTimestamp());
        Task writer = this.WriteControlAsync(lease.Outbound, frames, output, socket, end, failure);
        Task heartbeat = this.HeartbeatAsync(lease, lastSeen, end, failure);
        try
        {
            while (true)
            {
                ControlMessage? message;
                try
                {
                    message = (await ReadFrameAsync(reader, end.Token))?.Control;
                }
                catch (PlayerSessionException error)
                {
                    LogReaderFailed(this._logger, error.Message);
                    throw;
                }
                if (message is null)
                    throw PlayerSessionException.Closed();
                if (!PlayerMessages.IsExpectedFromPlayer(message))
                {
                    LogUnexpectedMessage(this._logger, PlayerMessages.KindOf(message));
                    throw PlayerSessionException.InvalidControl();
                }
                Volatile.Write(ref lastSeen.Value, Stopwatch.GetTimestamp());
                switch (await this._registry.HandleInboundAsync(lease.PlayerId, lease.Generation, message))
                {
                    case InboundDisposition.Disconnect:
                        return;
                    case InboundDisposition.ProtocolViolation:
                        LogSessionViolation(this._logger, PlayerMessages.KindOf(message));
                        throw PlayerSessionException.InvalidControl();
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (!end.IsCancellationRequested)
                throw;
            // The writer, the heartbeat, the registry or the server ended the connection
            if (failure.Value is PlayerSessionException ended)
                throw ended;
        }
        finally
        {
            this._registry.DisconnectIfGeneration(lease.PlayerId, lease.Generation);
            await end.CancelAsync();
            await Task.WhenAll(writer, heartbeat);
        }
    }

    /// <summary>
    /// Writes the audio of an attached session until the connection ends; the player is then removed. The player
    /// sends nothing on the audio connection, so anything it sends ends it.
    /// </summary>
    /// <param name="lease">What the audio connection of the player holds</param>
    /// <param name="audio">The queue towards the audio connection</param>
    /// <param name="reader">The frames from the player</param>
    /// <param name="frames">The encoder of the frames towards the player</param>
    /// <param name="output">The output towards the player</param>
    /// <param name="socket">The connection</param>
    /// <param name="shutdown">Stops the server</param>
    /// <exception cref="PlayerSessionException">Why the connection ended, unless it was closed by the server</exception>
    private async Task RelayAudioAsync(
        AudioLease lease,
        AudioQueue audio,
        FrameReader reader,
        FrameWriter frames,
        PipeWriter output,
        Socket socket,
        CancellationToken shutdown)
    {
        using CancellationTokenSource end = CancellationTokenSource.CreateLinkedTokenSource(shutdown, lease.Cancel);
        FirstFailure<PlayerSessionException> failure = new FirstFailure<PlayerSessionException>();
        Task writer = this.WriteAudioAsync(audio, lease.Flow, frames, output, socket, end, failure);
        try
        {
            throw await ReadFrameAsync(reader, end.Token) is null
                ? PlayerSessionException.Closed()
                : PlayerSessionException.InvalidControl();
        }
        catch (OperationCanceledException)
        {
            if (!end.IsCancellationRequested)
                throw;
            // The writer, the registry or the server ended the connection
            if (failure.Value is PlayerSessionException ended)
                throw ended;
        }
        finally
        {
            this._registry.DisconnectIfGeneration(lease.PlayerId, lease.Generation);
            await end.CancelAsync();
            await writer;
        }
    }

    /// <summary>
    /// The first frame of a connection, within the timeout; <see langword="null"/> when the server stops first.
    /// A failure is answered with <c>Reject</c>.
    /// </summary>
    /// <param name="reader">The frames from the peer</param>
    /// <param name="frames">The encoder of the frames towards the peer</param>
    /// <param name="output">The output towards the peer</param>
    /// <param name="invalid">The reason of the <c>Reject</c> of an invalid message</param>
    /// <param name="timedOut">The reason of the <c>Reject</c> of a handshake out of time</param>
    /// <param name="control">The connection is a control one, otherwise an audio one</param>
    /// <param name="shutdown">Stops the server</param>
    /// <exception cref="PlayerSessionException">The handshake failed</exception>
    private async Task<DecodedFrame?> HandshakeAsync(
        FrameReader reader,
        FrameWriter frames,
        PipeWriter output,
        string invalid,
        string timedOut,
        bool control,
        CancellationToken shutdown)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        deadline.CancelAfter(this._timeout);
        DecodedFrame? first;
        try
        {
            first = await ReadFrameAsync(reader, deadline.Token);
        }
        catch (OperationCanceledException)
        {
            if (shutdown.IsCancellationRequested)
                return null;
            await this.RejectAsync(frames, output, RejectCode.HandshakeTimeout, timedOut, shutdown);
            throw PlayerSessionException.Timeout();
        }
        catch (PlayerSessionException error)
        {
            // Only the control handshake tells the player which constraint of its Hello failed
            RejectCode code = RejectCode.ProtocolViolation;
            if (control && error.InnerException is ProtocolException protocol && protocol.Error == ProtocolError.InvalidMessage)
            {
                if (protocol.MessageError == TypeError.InvalidPlayerId)
                {
                    code = RejectCode.InvalidPlayerId;
                }
                else if (protocol.MessageError == TypeError.InvalidCapabilities)
                {
                    code = RejectCode.InvalidCapabilities;
                }
            }
            await this.RejectAsync(frames, output, code, invalid, shutdown);
            throw;
        }
        return first ?? throw PlayerSessionException.Closed();
    }

    /// <summary>
    /// The next control frame, or <see langword="null"/> when the peer closed on a frame boundary
    /// </summary>
    /// <param name="reader">The frames from the peer</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <exception cref="PlayerSessionException">The socket failed, the frames broke the protocol, or an audio frame arrived</exception>
    private static async ValueTask<DecodedFrame?> ReadFrameAsync(FrameReader reader, CancellationToken cancellation)
    {
        DecodedFrame? frame;
        try
        {
            frame = await reader.ReadAsync(cancellation);
        }
        catch (ProtocolException error)
        {
            throw PlayerSessionException.Protocol(error);
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is SocketException))
                throw;
            throw PlayerSessionException.Io(error);
        }
        if (frame is null)
            return null;
        if (frame.Value.Kind != FrameKind.Control)
            throw PlayerSessionException.InvalidControl();
        return frame;
    }

    /// <summary>
    /// Sends <c>Reject</c> to a connection still in its handshake, within the timeout
    /// </summary>
    /// <param name="frames">The encoder of the frames towards the peer</param>
    /// <param name="output">The output towards the peer</param>
    /// <param name="code">The code of the refusal</param>
    /// <param name="message">The reason of the refusal</param>
    /// <param name="shutdown">Stops the server</param>
    /// <exception cref="PlayerSessionException">The write failed or did not complete in time</exception>
    private async Task RejectAsync(FrameWriter frames, PipeWriter output, RejectCode code, string message, CancellationToken shutdown)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        deadline.CancelAfter(this._timeout);
        frames.WriteControl(new ControlMessage.Reject { Code = code, Message = message }, output);
        try
        {
            await output.FlushAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            throw PlayerSessionException.Timeout();
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is SocketException))
                throw;
            throw PlayerSessionException.Io(error);
        }
    }

    /// <summary>
    /// Writes the queued control messages, each within the timeout, until the connection ends; any end of the writer
    /// ends the connection
    /// </summary>
    /// <param name="queue">The control messages towards the player</param>
    /// <param name="frames">The encoder of the frames towards the player</param>
    /// <param name="output">The output towards the player</param>
    /// <param name="socket">The connection, shut for sending once the queue completes</param>
    /// <param name="end">Ends the connection</param>
    /// <param name="failure">Receives why the writer failed</param>
    private async Task WriteControlAsync(
        ChannelReader<ControlMessage> queue,
        FrameWriter frames,
        PipeWriter output,
        Socket socket,
        CancellationTokenSource end,
        FirstFailure<PlayerSessionException> failure)
    {
        FlushDeadline deadline = new FlushDeadline(this._timeout, end.Token);
        try
        {
            while (await queue.WaitToReadAsync(end.Token))
            {
                while (queue.TryRead(out ControlMessage? message))
                {
                    frames.WriteControl(message, output);
                    await deadline.FlushAsync(output);
                }
            }
            await output.CompleteAsync();
            socket.Shutdown(SocketShutdown.Send);
        }
        catch (OperationCanceledException)
        {
            if (!end.IsCancellationRequested)
                throw;
            return;
        }
        catch (Exception error)
        {
            PlayerSessionException? ended = WriteFailureOf(error);
            if (ended is null)
                throw;
            LogWriterFailed(this._logger, ended.Message);
            failure.Set(ended);
        }
        finally
        {
            deadline.Dispose();
        }
        await end.CancelAsync();
    }

    /// <summary>
    /// Writes the queued audio frames, each within the timeout, until the connection ends. Audio of an epoch that the
    /// flow does not accept any more is dropped. Any end of the writer ends the connection.
    /// </summary>
    /// <param name="queue">The frames towards the audio connection</param>
    /// <param name="flow">The flow that decides whether queued audio is still current</param>
    /// <param name="frames">The encoder of the frames towards the player</param>
    /// <param name="output">The output towards the player</param>
    /// <param name="socket">The connection, shut for sending once the queue completes</param>
    /// <param name="end">Ends the connection</param>
    /// <param name="failure">Receives why the writer failed</param>
    private async Task WriteAudioAsync(
        AudioQueue queue,
        SendFlow flow,
        FrameWriter frames,
        PipeWriter output,
        Socket socket,
        CancellationTokenSource end,
        FirstFailure<PlayerSessionException> failure)
    {
        FlushDeadline deadline = new FlushDeadline(this._timeout, end.Token);
        try
        {
            while (await queue.ReadAsync(end.Token) is AudioOutbound frame)
            {
                if (frame.Control is not null)
                {
                    frames.WriteControl(frame.Control, output);
                }
                else
                {
                    try
                    {
                        bool current;
                        lock (flow.Gate)
                        {
                            current = flow.AcceptsQueuedEpoch(frame.Header.Epoch);
                        }
                        if (!current)
                            continue;
                        FrameWriter.WriteAudio(frame.Header, frame.Data.AsSpan(0, frame.Length), output);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(frame.Data!);
                    }
                }
                await deadline.FlushAsync(output);
            }
            await output.CompleteAsync();
            socket.Shutdown(SocketShutdown.Send);
        }
        catch (OperationCanceledException)
        {
            if (!end.IsCancellationRequested)
                throw;
            return;
        }
        catch (Exception error)
        {
            PlayerSessionException? ended = WriteFailureOf(error);
            if (ended is null)
                throw;
            failure.Set(ended);
        }
        finally
        {
            deadline.Dispose();
        }
        await end.CancelAsync();
    }

    /// <summary>
    /// Sends a heartbeat at once and then at every interval, and ends the connection when the player has been silent,
    /// or without its audio connection, for the timeout
    /// </summary>
    /// <param name="lease">What the control connection of the player holds</param>
    /// <param name="lastSeen">The timestamp of the last message from the player</param>
    /// <param name="end">Ends the connection</param>
    /// <param name="failure">Receives why the heartbeat ended the connection</param>
    private async Task HeartbeatAsync(ControlLease lease, StrongBox<long> lastSeen, CancellationTokenSource end, FirstFailure<PlayerSessionException> failure)
    {
        long started = Stopwatch.GetTimestamp();
        ulong nonce = 0;
        using PeriodicTimer ticks = new PeriodicTimer(this._heartbeatInterval);
        try
        {
            do
            {
                long now = Stopwatch.GetTimestamp();
                if (Stopwatch.GetElapsedTime(Volatile.Read(ref lastSeen.Value), now) >= this._timeout
                    || (!lease.Ready.IsCompleted && Stopwatch.GetElapsedTime(started, now) >= this._timeout))
                {
                    failure.Set(PlayerSessionException.Timeout());
                    break;
                }
                if (nonce == ulong.MaxValue)
                {
                    failure.Set(PlayerSessionException.Closed());
                    break;
                }
                nonce++;
                if (!lease.Control.TryWrite(new ControlMessage.Heartbeat { Session = lease.Session, Nonce = new WireU64(nonce) }))
                {
                    failure.Set(PlayerSessionException.QueueFull());
                    break;
                }
            }
            while (await ticks.WaitForNextTickAsync(end.Token));
        }
        catch (OperationCanceledException)
        {
            if (!end.IsCancellationRequested)
                throw;
            return;
        }
        await end.CancelAsync();
    }

    /// <summary>
    /// Sets <paramref name="socket"/> to send small frames at once and returns the address of its peer as the API
    /// shows it, without an IPv6 scope
    /// </summary>
    /// <param name="socket">The connection</param>
    /// <exception cref="PlayerSessionException">The peer is already gone</exception>
    private static string PeerAddressOf(Socket socket)
    {
        try
        {
            socket.NoDelay = true;
            IPEndPoint peer = (IPEndPoint)socket.RemoteEndPoint!;
            return new IPAddress(peer.Address.GetAddressBytes()).ToString();
        }
        catch (SocketException error)
        {
            throw PlayerSessionException.Io(error);
        }
    }

    /// <summary>
    /// The end of a connection that a failed write means; <see langword="null"/> for a failure that is not the
    /// connection's
    /// </summary>
    /// <param name="error">The failure of the write</param>
    private static PlayerSessionException? WriteFailureOf(Exception error)
    {
        switch (error)
        {
            case PlayerSessionException session:
                return session;
            case ProtocolException protocol:
                return PlayerSessionException.Protocol(protocol);
            case IOException:
            case SocketException:
                return PlayerSessionException.Io(error);
            default:
                return null;
        }
    }

    /// <summary>
    /// Logs that the registry refused a player
    /// </summary>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "player registration rejected error={Error}")]
    private static partial void LogRegistrationRejected(ILogger logger, string error);

    /// <summary>
    /// Logs a player refused for its protocol version, with the reason it receives
    /// </summary>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "player rejected for its protocol version player_id={PlayerId} reason={Reason}")]
    private static partial void LogProtocolVersionRejected(ILogger logger, string playerId, string reason);

    /// <summary>
    /// Logs that the control writer failed
    /// </summary>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "player control writer failed error={Error}")]
    private static partial void LogWriterFailed(ILogger logger, string error);

    /// <summary>
    /// Logs that the control reader failed
    /// </summary>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "player control reader failed error={Error}")]
    private static partial void LogReaderFailed(ILogger logger, string error);

    /// <summary>
    /// Logs a control message a player does not send
    /// </summary>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "unexpected player control message kind={Kind}")]
    private static partial void LogUnexpectedMessage(ILogger logger, string kind);

    /// <summary>
    /// Logs a control message that does not fit the state of the session
    /// </summary>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "player control message violated session state kind={Kind}")]
    private static partial void LogSessionViolation(ILogger logger, string kind);

    /// <summary>
    /// Logs that the registry refused an audio connection
    /// </summary>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "player audio attachment rejected error={Error}")]
    private static partial void LogAttachRejected(ILogger logger, AttachError error);

    #endregion

    #region Nested classes

    /// <summary>
    /// The timer of the flushes of one writer: it runs only during a flush, so a pause between two frames never counts
    /// against it
    /// </summary>
    private sealed class FlushDeadline : IDisposable
    {
        #region Fields

        /// <summary>
        /// How long a flush may take
        /// </summary>
        private readonly TimeSpan _timeout;

        /// <summary>
        /// Ends the connection
        /// </summary>
        private readonly CancellationToken _end;

        /// <summary>
        /// The source of the timer, linked to <see cref="_end"/>
        /// </summary>
        private CancellationTokenSource _source;

        #endregion

        #region Constructor

        /// <summary>
        /// The timer of flushes that take at most <paramref name="timeout"/>, until <paramref name="end"/>
        /// </summary>
        /// <param name="timeout">How long a flush may take</param>
        /// <param name="end">Ends the connection</param>
        public FlushDeadline(TimeSpan timeout, CancellationToken end)
        {
            this._timeout = timeout;
            this._end = end;
            this._source = CancellationTokenSource.CreateLinkedTokenSource(end);
        }

        #endregion

        #region Public methods

        /// <summary>
        /// Flushes <paramref name="output"/> within the timeout
        /// </summary>
        /// <param name="output">The output to flush</param>
        /// <exception cref="PlayerSessionException">The flush did not complete in time</exception>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
        public async ValueTask FlushAsync(PipeWriter output)
        {
            if (this._source.IsCancellationRequested && !this._end.IsCancellationRequested)
            {
                // The timer fired just after the previous flush had completed: the next one starts from a fresh source
                this._source.Dispose();
                this._source = CancellationTokenSource.CreateLinkedTokenSource(this._end);
            }
            this._source.CancelAfter(this._timeout);
            try
            {
                await output.FlushAsync(this._source.Token);
            }
            catch (OperationCanceledException)
            {
                if (this._end.IsCancellationRequested)
                    throw;
                throw PlayerSessionException.Timeout();
            }
            this._source.CancelAfter(Timeout.InfiniteTimeSpan);
        }

        /// <summary>
        /// Releases the source of the timer
        /// </summary>
        public void Dispose() => this._source.Dispose();

        #endregion
    }

    #endregion
}
