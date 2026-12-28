// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxHPA.Protocol;
using LuxHPA.Protocol.Framing;
using LuxHPA.Protocol.Messages;
using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net.WebSockets;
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
    /// The connection failed
    /// </summary>
    /// <param name="error">The failure of the connection</param>
    /// <returns>The exception</returns>
    public static PlayerSessionException Io(Exception error) => new PlayerSessionException($"I/O error: {error.Message}", error);

    /// <summary>
    /// The frames broke the protocol
    /// </summary>
    /// <param name="error">The violation</param>
    /// <returns>The exception</returns>
    public static PlayerSessionException Protocol(ProtocolException error) => new PlayerSessionException($"protocol error: {error.Message}", error) { Violation = true };

    /// <summary>
    /// A message the session does not accept at this point
    /// </summary>
    /// <returns>The exception</returns>
    public static PlayerSessionException InvalidControl() => new PlayerSessionException("protocol error: control JSON is invalid or non-canonical") { Violation = true };

    /// <summary>
    /// The peer closed the connection
    /// </summary>
    /// <returns>The exception</returns>
    public static PlayerSessionException Closed() => new PlayerSessionException("connection closed");

    /// <summary>
    /// The peer was silent, or a write did not complete, in time
    /// </summary>
    /// <returns>The exception</returns>
    public static PlayerSessionException Timeout() => new PlayerSessionException("connection timed out");

    /// <summary>
    /// The handshake was refused and the player was sent a <c>Reject</c>
    /// </summary>
    /// <returns>The exception</returns>
    public static PlayerSessionException Rejected() => new PlayerSessionException("connection rejected");

    /// <summary>
    /// The bounded queue towards the player's writer is full
    /// </summary>
    /// <returns>The exception</returns>
    public static PlayerSessionException QueueFull() => new PlayerSessionException("bounded writer queue is full");

    #endregion

    #region Properties

    /// <summary>
    /// The player broke the protocol: its session ends instead of waiting for it to resume
    /// </summary>
    public bool Violation { get; private init; }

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
    /// The time between two heartbeats
    /// </summary>
    private readonly TimeSpan _heartbeatInterval;

    /// <summary>
    /// How long a player may be silent, and a frame may take to write
    /// </summary>
    private readonly TimeSpan _timeout;

    /// <summary>
    /// How long the session of a player that lost its connections waits for it to resume
    /// </summary>
    private readonly TimeSpan _grace;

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
    /// <param name="heartbeatInterval">The time between two heartbeats</param>
    /// <param name="timeout">How long a player may be silent, and a frame may take to write</param>
    /// <param name="grace">How long the session of a player that lost its connections waits for it to resume</param>
    /// <param name="logger">The log of the connections</param>
    public PlayerSession(PlayerRegistry registry, TimeSpan heartbeatInterval, TimeSpan timeout, TimeSpan grace, ILogger logger)
    {
        this._registry = registry;
        this._heartbeatInterval = heartbeatInterval;
        this._timeout = timeout;
        this._grace = grace;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Runs a control connection: expects <c>Hello</c> with the protocol version of the server, registers the player
    /// or resumes its session, sends <c>Welcome</c>, then relays its messages to the registry and sends heartbeats until
    /// the connection ends. A player of another protocol version is refused and recorded in the registry.
    /// </summary>
    /// <param name="stream">The connection, which the caller closes</param>
    /// <param name="address">The address of the player, as text</param>
    /// <param name="client">Who connects: the home network, or a device logged in through the proxy</param>
    /// <param name="permit">The handshake slot of the connection, given back once the player is registered</param>
    /// <param name="shutdown">Ends the connection: the stop of the server or the loss of the connection</param>
    /// <exception cref="PlayerSessionException">Why the connection ended, unless it was closed by the server</exception>
    public async Task ControlAsync(WebSocketStream stream, string address, string client, HandshakePermit permit, CancellationToken shutdown)
    {
        PipeReader input = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        PipeWriter output = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
        try
        {
            FrameReader reader = new FrameReader(input, hello: true);
            FrameWriter frames = new FrameWriter();
            DecodedFrame? first = await this.HandshakeAsync(stream.WebSocket, input, reader, frames, output, "invalid control handshake", "control handshake timed out", true, shutdown);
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
                    new HelloData(hello.PlayerId, hello.ConfigSource, hello.Name, hello.Info, hello.Capabilities, hello.PlayerJiffies, address, client, hello.Resume),
                    shutdown);
            }
            catch (RegistrationException error)
            {
                LogRegistrationRejected(this._logger, error.Message);
                await this.RejectAsync(frames, output, error.Code, error.ClientMessage, shutdown);
                throw PlayerSessionException.Rejected();
            }
            permit.Dispose();
            LogPlayerConnected(this._logger, hello.PlayerId, hello.Name, address, hello.Info.Version.Version);

            ControlMessage.Welcome welcome = new ControlMessage.Welcome
            {
                Session = lease.Session,
                AudioToken = lease.AudioToken,
                HeartbeatIntervalMs = (uint)this._heartbeatInterval.TotalMilliseconds,
                TimeoutMs = (uint)this._timeout.TotalMilliseconds,
                ProtocolVersion = ProtocolVersion.Current,
                ResumeToken = lease.ResumeToken,
                GraceMs = (uint)this._grace.TotalMilliseconds,
                Resumed = lease.Resumed,
            };
            if (!lease.Control.TryWrite(welcome))
            {
                this._registry.Release(lease.PlayerId, lease.Generation, lease.Connection, false, this._grace);
                throw PlayerSessionException.QueueFull();
            }
            try
            {
                await this.RelayControlAsync(lease, reader, frames, output, stream.WebSocket, shutdown);
            }
            catch (Exception error)
            {
                LogPlayerDisconnected(this._logger, lease.PlayerId, error.Message);
                throw;
            }
            LogPlayerDisconnected(this._logger, lease.PlayerId, "closed by the server");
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
    /// <param name="stream">The connection, which the caller closes</param>
    /// <param name="address">The address of the player, as text</param>
    /// <param name="permit">The handshake slot of the connection, given back once the connection is attached</param>
    /// <param name="shutdown">Ends the connection: the stop of the server or the loss of the connection</param>
    /// <exception cref="PlayerSessionException">Why the connection ended, unless it was closed by the server</exception>
    public async Task AudioAsync(WebSocketStream stream, string address, HandshakePermit permit, CancellationToken shutdown)
    {
        PipeReader input = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        PipeWriter output = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true));
        try
        {
            FrameReader reader = new FrameReader(input);
            FrameWriter frames = new FrameWriter();
            DecodedFrame? first = await this.HandshakeAsync(stream.WebSocket, input, reader, frames, output, "invalid audio handshake", "audio handshake timed out", false, shutdown);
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
                await this.RelayAudioAsync(lease, audio, reader, frames, output, stream.WebSocket, shutdown);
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
    /// connection ends; the session is then suspended or removed. When the server ends the connection, the writer closes the
    /// WebSocket and the reader drops what the player still sends, until the player answers the close or the timeout
    /// passes.
    /// </summary>
    /// <param name="lease">What the control connection of the player holds</param>
    /// <param name="reader">The frames from the player</param>
    /// <param name="frames">The encoder of the frames towards the player</param>
    /// <param name="output">The output towards the player</param>
    /// <param name="socket">The connection</param>
    /// <param name="shutdown">Ends the connection</param>
    /// <exception cref="PlayerSessionException">Why the connection ended, unless it was closed by the server</exception>
    private async Task RelayControlAsync(ControlLease lease, FrameReader reader, FrameWriter frames, PipeWriter output, WebSocket socket, CancellationToken shutdown)
    {
        // The first failure of the reader, the writer or the heartbeat ends the connection. A cancelled read aborts the
        // WebSocket, so the reads stop only at the timeout after the end, when the player has not answered the close
        using CancellationTokenSource end = CancellationTokenSource.CreateLinkedTokenSource(shutdown, lease.Cancel);
        using CancellationTokenSource abort = new CancellationTokenSource();
        using CancellationTokenRegistration bound = end.Token.Register(() => abort.CancelAfter(this._timeout));
        FirstFailure<PlayerSessionException> failure = new FirstFailure<PlayerSessionException>();
        StrongBox<long> lastSeen = new StrongBox<long>(Stopwatch.GetTimestamp());
        Task writer = this.WriteControlAsync(lease.Outbound, frames, output, socket, end, abort.Token, failure);
        Task heartbeat = this.HeartbeatAsync(lease, lastSeen, end, failure);
        // A broken protocol, or a fatal error of the player, ends the session; a lost connection suspends it
        bool ends = false;
        try
        {
            while (true)
            {
                ControlMessage? message;
                try
                {
                    message = (await ReadFrameAsync(reader, abort.Token))?.Control;
                }
                catch (PlayerSessionException error)
                {
                    if (end.IsCancellationRequested)
                        break;
                    LogReaderFailed(this._logger, error.Message);
                    throw;
                }
                if (message is null)
                {
                    if (end.IsCancellationRequested)
                        break;
                    throw PlayerSessionException.Closed();
                }
                // The messages that cross the close of the server are dropped
                if (end.IsCancellationRequested)
                    continue;
                if (!PlayerMessages.IsExpectedFromPlayer(message))
                {
                    LogUnexpectedMessage(this._logger, PlayerMessages.KindOf(message));
                    throw PlayerSessionException.InvalidControl();
                }
                Volatile.Write(ref lastSeen.Value, Stopwatch.GetTimestamp());
                switch (await this._registry.HandleInboundAsync(lease.PlayerId, lease.Generation, message))
                {
                    case InboundDisposition.Disconnect:
                        ends = true;
                        await end.CancelAsync();
                        break;
                    case InboundDisposition.ProtocolViolation:
                        LogSessionViolation(this._logger, PlayerMessages.KindOf(message));
                        throw PlayerSessionException.InvalidControl();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The player did not answer the close within the timeout
            if (!abort.IsCancellationRequested)
                throw;
        }
        catch (PlayerSessionException error) when (error.Violation)
        {
            ends = true;
            throw;
        }
        finally
        {
            this._registry.Release(lease.PlayerId, lease.Generation, lease.Connection, ends, this._grace);
            await end.CancelAsync();
            await Task.WhenAll(writer, heartbeat);
        }
        // The writer, the heartbeat, the registry or the server ended the connection
        if (failure.Value is PlayerSessionException ended)
            throw ended;
    }

    /// <summary>
    /// Writes the audio of an attached session until the connection ends; the session is then suspended or removed. The player
    /// sends nothing on the audio connection, so anything it sends ends it. When the server ends the connection, the
    /// writer closes the WebSocket and the reader waits until the player answers the close or the timeout passes.
    /// </summary>
    /// <param name="lease">What the audio connection of the player holds</param>
    /// <param name="audio">The queue towards the audio connection</param>
    /// <param name="reader">The frames from the player</param>
    /// <param name="frames">The encoder of the frames towards the player</param>
    /// <param name="output">The output towards the player</param>
    /// <param name="socket">The connection</param>
    /// <param name="shutdown">Ends the connection</param>
    /// <exception cref="PlayerSessionException">Why the connection ended, unless it was closed by the server</exception>
    private async Task RelayAudioAsync(
        AudioLease lease,
        AudioQueue audio,
        FrameReader reader,
        FrameWriter frames,
        PipeWriter output,
        WebSocket socket,
        CancellationToken shutdown)
    {
        // A cancelled read aborts the WebSocket, so the read stops only at the timeout after the end, when the player
        // has not answered the close
        using CancellationTokenSource end = CancellationTokenSource.CreateLinkedTokenSource(shutdown, lease.Cancel);
        using CancellationTokenSource abort = new CancellationTokenSource();
        using CancellationTokenRegistration bound = end.Token.Register(() => abort.CancelAfter(this._timeout));
        FirstFailure<PlayerSessionException> failure = new FirstFailure<PlayerSessionException>();
        Task writer = this.WriteAudioAsync(audio, lease.Flow, frames, output, socket, end, abort.Token, failure);
        // A frame of the player on the audio connection ends the session; a lost connection suspends it
        bool ends = false;
        try
        {
            DecodedFrame? frame;
            try
            {
                frame = await ReadFrameAsync(reader, abort.Token);
            }
            catch (PlayerSessionException)
            {
                if (!end.IsCancellationRequested)
                    throw;
                frame = null;
            }
            if (!end.IsCancellationRequested)
                throw frame is null ? PlayerSessionException.Closed() : PlayerSessionException.InvalidControl();
        }
        catch (OperationCanceledException)
        {
            // The player did not answer the close within the timeout
            if (!abort.IsCancellationRequested)
                throw;
        }
        catch (PlayerSessionException error) when (error.Violation)
        {
            ends = true;
            throw;
        }
        finally
        {
            this._registry.Release(lease.PlayerId, lease.Generation, lease.Connection, ends, this._grace);
            await end.CancelAsync();
            await writer;
        }
        // The writer, the registry or the server ended the connection
        if (failure.Value is PlayerSessionException ended)
            throw ended;
    }

    /// <summary>
    /// The first frame of a connection, within the timeout; <see langword="null"/> when the connection ends first.
    /// A failure is answered with <c>Reject</c>.
    /// </summary>
    /// <param name="socket">The connection, closed after the <c>Reject</c> of a handshake out of time</param>
    /// <param name="input">The input from the peer, whose read the timeout cancels once the peer had the time to answer the close</param>
    /// <param name="reader">The frames from the peer</param>
    /// <param name="frames">The encoder of the frames towards the peer</param>
    /// <param name="output">The output towards the peer</param>
    /// <param name="invalid">The reason of the <c>Reject</c> of an invalid message</param>
    /// <param name="timedOut">The reason of the <c>Reject</c> of a handshake out of time</param>
    /// <param name="control">The connection is a control one, otherwise an audio one</param>
    /// <param name="shutdown">Ends the connection</param>
    /// <returns>The first frame; <see langword="null"/> when <paramref name="shutdown"/> ends the connection first</returns>
    /// <exception cref="PlayerSessionException">The handshake failed</exception>
    private async Task<DecodedFrame?> HandshakeAsync(
        WebSocket socket,
        PipeReader input,
        FrameReader reader,
        FrameWriter frames,
        PipeWriter output,
        string invalid,
        string timedOut,
        bool control,
        CancellationToken shutdown)
    {
        // A cancelled read aborts the WebSocket, so the timeout leaves the read running while the Reject and the close
        // go out, and until the peer answers the close or the timeout passes again
        Task<DecodedFrame?> read = ReadFrameAsync(reader, shutdown).AsTask();
        DecodedFrame? first;
        try
        {
            first = await read.WaitAsync(this._timeout);
        }
        catch (TimeoutException)
        {
            using CancellationTokenSource closing = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
            closing.CancelAfter(this._timeout);
            try
            {
                await this.RejectAsync(frames, output, RejectCode.HandshakeTimeout, timedOut, shutdown);
                await CloseOutputAsync(socket, closing.Token);
                await ((Task)read.WaitAsync(closing.Token)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            finally
            {
                input.CancelPendingRead();
                // The read ends with the answer of the peer or with the cancellation, and its outcome is dropped
                await ((Task)read).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            throw PlayerSessionException.Timeout();
        }
        catch (OperationCanceledException)
        {
            if (!shutdown.IsCancellationRequested)
                throw;
            return null;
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
    /// <returns>The control frame; <see langword="null"/> when the peer closed on a frame boundary</returns>
    /// <exception cref="PlayerSessionException">The connection failed, the frames broke the protocol, or an audio frame arrived</exception>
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
            if (!(error is IOException || error is WebSocketException))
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
            if (WriteFailureOf(error) is not PlayerSessionException ended)
                throw;
            throw ended;
        }
    }

    /// <summary>
    /// Writes the queued control messages, each within the timeout, until the connection ends; any end of the writer
    /// ends the connection
    /// </summary>
    /// <param name="queue">The control messages towards the player</param>
    /// <param name="frames">The encoder of the frames towards the player</param>
    /// <param name="output">The output towards the player</param>
    /// <param name="socket">The connection, closed for sending when the writer ends</param>
    /// <param name="end">Ends the connection</param>
    /// <param name="closing">Cancels the close of the connection</param>
    /// <param name="failure">Receives why the writer failed</param>
    private async Task WriteControlAsync(
        ChannelReader<ControlMessage> queue,
        FrameWriter frames,
        PipeWriter output,
        WebSocket socket,
        CancellationTokenSource end,
        CancellationToken closing,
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
        }
        catch (OperationCanceledException)
        {
            if (!end.IsCancellationRequested)
                throw;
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
        await CloseOutputAsync(socket, closing);
    }

    /// <summary>
    /// Writes the queued audio frames, each within the timeout, until the connection ends. Audio of an epoch that the
    /// flow does not accept any more is dropped. Any end of the writer ends the connection.
    /// </summary>
    /// <param name="queue">The frames towards the audio connection</param>
    /// <param name="flow">The flow that decides whether queued audio is still current</param>
    /// <param name="frames">The encoder of the frames towards the player</param>
    /// <param name="output">The output towards the player</param>
    /// <param name="socket">The connection, closed for sending when the writer ends</param>
    /// <param name="end">Ends the connection</param>
    /// <param name="closing">Cancels the close of the connection</param>
    /// <param name="failure">Receives why the writer failed</param>
    private async Task WriteAudioAsync(
        AudioQueue queue,
        SendFlow flow,
        FrameWriter frames,
        PipeWriter output,
        WebSocket socket,
        CancellationTokenSource end,
        CancellationToken closing,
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
                else if (frame.Data is null)
                {
                    // The blocks a resumed player misses, each from the flow while the epoch is current
                    for (ulong sequence = frame.Header.Sequence.Value; sequence < frame.Header.Sequence.Value + (ulong)frame.Length; sequence++)
                    {
                        bool written;
                        lock (flow.Gate)
                        {
                            written = flow.WriteRetained(frame.Header.Epoch, sequence, output);
                        }
                        if (!written)
                            break;
                        await deadline.FlushAsync(output);
                    }
                    continue;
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
        }
        catch (OperationCanceledException)
        {
            if (!end.IsCancellationRequested)
                throw;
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
        await CloseOutputAsync(socket, closing);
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
    /// Sends the close of the WebSocket while the connection takes it; a connection already aborted or closed ends
    /// as it is
    /// </summary>
    /// <param name="socket">The connection</param>
    /// <param name="cancellation">Cancels the close, which aborts the connection</param>
    private static async Task CloseOutputAsync(WebSocket socket, CancellationToken cancellation)
    {
        if (socket.State != WebSocketState.Open && socket.State != WebSocketState.CloseReceived)
            return;
        try
        {
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cancellation);
        }
        catch (Exception error)
        {
            // The connection broke or the close took too long: it ends aborted
            if (!(error is IOException || error is WebSocketException || error is OperationCanceledException))
                throw;
        }
    }

    /// <summary>
    /// The end of a connection that a failed write means; <see langword="null"/> for a failure that is not the
    /// connection's
    /// </summary>
            // The stream takes no write once the peer closed the WebSocket
            case NotSupportedException:
    /// <param name="error">The failure of the write</param>
    /// <returns>The end of the connection; <see langword="null"/> for a failure that is not the connection's</returns>
    private static PlayerSessionException? WriteFailureOf(Exception error)
    {
        switch (error)
        {
            case PlayerSessionException session:
                return session;
            case ProtocolException protocol:
                return PlayerSessionException.Protocol(protocol);
            case IOException:
            case WebSocketException:
                return PlayerSessionException.Io(error);
            default:
                return null;
        }
    }

    /// <summary>
    /// Logs that the registry refused a player
    /// </summary>
    /// <param name="logger">The log of the connections</param>
    /// <param name="error">The message of the refusal</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "player registration rejected error={Error}")]
    private static partial void LogRegistrationRejected(ILogger logger, string error);

    /// <summary>
    /// Logs a player whose control connection the registry took
    /// </summary>
    /// <param name="logger">The log of the connections</param>
    /// <param name="playerId">The player</param>
    /// <param name="name">The name the player declared</param>
    /// <param name="address">The address of the player</param>
    /// <param name="version">The version of the player</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "player connected player_id={PlayerId} name={Name} address={Address} version={Version}")]
    private static partial void LogPlayerConnected(ILogger logger, string playerId, string? name, string address, string version);

    /// <summary>
    /// Logs the end of the control connection of a player
    /// </summary>
    /// <param name="logger">The log of the connections</param>
    /// <param name="playerId">The player</param>
    /// <param name="reason">Why the connection ended</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "player disconnected player_id={PlayerId} reason={Reason}")]
    private static partial void LogPlayerDisconnected(ILogger logger, string playerId, string reason);

    /// <summary>
    /// Logs a player refused for its protocol version, with the reason it receives
    /// </summary>
    /// <param name="logger">The log of the connections</param>
    /// <param name="playerId">The id the player declared</param>
    /// <param name="reason">The reason the player receives</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "player rejected for its protocol version player_id={PlayerId} reason={Reason}")]
    private static partial void LogProtocolVersionRejected(ILogger logger, string playerId, string reason);

    /// <summary>
    /// Logs that the control writer failed
    /// </summary>
    /// <param name="logger">The log of the connections</param>
    /// <param name="error">The message of the failure of the writer</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "player control writer failed error={Error}")]
    private static partial void LogWriterFailed(ILogger logger, string error);

    /// <summary>
    /// Logs that the control reader failed
    /// </summary>
    /// <param name="logger">The log of the connections</param>
    /// <param name="error">The message of the failure of the reader</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "player control reader failed error={Error}")]
    private static partial void LogReaderFailed(ILogger logger, string error);

    /// <summary>
    /// Logs a control message a player does not send
    /// </summary>
    /// <param name="logger">The log of the connections</param>
    /// <param name="kind">The kind of the message</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "unexpected player control message kind={Kind}")]
    private static partial void LogUnexpectedMessage(ILogger logger, string kind);

    /// <summary>
    /// Logs a control message that does not fit the state of the session
    /// </summary>
    /// <param name="logger">The log of the connections</param>
    /// <param name="kind">The kind of the message</param>
    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "player control message violated session state kind={Kind}")]
    private static partial void LogSessionViolation(ILogger logger, string kind);

    /// <summary>
    /// Logs that the registry refused an audio connection
    /// </summary>
    /// <param name="logger">The log of the connections</param>
    /// <param name="error">Why the registry refused the connection</param>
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
