// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Sources;
using LuxHPA.Protocol.Framing;
using LuxHPA.Protocol.Messages;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace LuxDsp.Engine.Players;

/// <summary>
/// A frame queued for the audio connection: a control message, an audio block whose buffer, rented from
/// <see cref="ArrayPool{T}.Shared"/>, the queue owns until the writer returns it, or the blocks a resumed player
/// misses, which the flow keeps
/// </summary>
/// <param name="Control">The control message, or <see langword="null"/> for audio</param>
/// <param name="Header">The audio metadata; of the first block missed, for the blocks a resumed player misses</param>
/// <param name="Data">The audio buffer; <see langword="null"/> for the blocks a resumed player misses</param>
/// <param name="Length">The bytes of <paramref name="Data"/> that hold the audio, or the count of the blocks missed</param>
internal readonly record struct AudioOutbound(ControlMessage? Control, AudioHeader Header, byte[]? Data, int Length)
{
    /// <summary>
    /// The blocks a resumed player misses, from <paramref name="first"/> on
    /// </summary>
    /// <param name="first">The epoch and the sequence of the first block</param>
    /// <param name="count">The blocks</param>
    /// <returns>The frame</returns>
    public static AudioOutbound Retained(AudioHeader first, ulong count) => new AudioOutbound(null, first, null, (int)count);
}

/// <summary>
/// The frames queued towards the audio connection, at most <see cref="Capacity"/>: a sender reserves a slot first,
/// and the writer frees it once it has taken the frame
/// </summary>
internal sealed class AudioQueue
{
    #region Constants

    /// <summary>
    /// Frames queued at once
    /// </summary>
    private const int Capacity = 8;

    #endregion

    #region Fields

    /// <summary>
    /// The frames queued, in order
    /// </summary>
    private readonly Channel<AudioOutbound> _frames = Channel.CreateUnbounded<AudioOutbound>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>
    /// The lock of the free slots and of the waiters
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The senders that found no free slot, woken by the next slot freed or by the disconnect
    /// </summary>
    private readonly Waiters _waiters = new Waiters();

    /// <summary>
    /// Wakes the reader at every frame queued and at the close
    /// </summary>
    private readonly Notify _readable = new Notify();

    /// <summary>
    /// Slots free now
    /// </summary>
    private int _free = Capacity;

    #endregion

    #region Public methods

    /// <summary>
    /// Takes a free slot without waiting. When none is free, <paramref name="wake"/>, if given, is woken by the next
    /// slot freed or by <see cref="WakeWaiters"/>.
    /// </summary>
    /// <param name="wake">Woken when a slot may be free</param>
    /// <returns>Whether it took a slot</returns>
    public bool TryReserve(Notify? wake = null)
    {
        lock (this._gate)
        {
            if (this._free > 0)
            {
                this._free--;
                return true;
            }
            if (wake is not null)
                this._waiters.Add(wake);
            return false;
        }
    }

    /// <summary>
    /// Gives back a slot taken and not used
    /// </summary>
    public void Unreserve()
    {
        lock (this._gate)
        {
            this._free++;
            this._waiters.WakeAll();
        }
    }

    /// <summary>
    /// Wakes the senders waiting for a slot, so they see that the player disconnected
    /// </summary>
    public void WakeWaiters()
    {
        lock (this._gate)
        {
            this._waiters.WakeAll();
        }
    }

    /// <summary>
    /// Queues a frame into a reserved slot. Once the queue is closed the frame is dropped and its buffer
    /// returned; its slot stays taken
    /// </summary>
    /// <param name="frame">The frame</param>
    public void Write(in AudioOutbound frame)
    {
        if (!this._frames.Writer.TryWrite(frame))
        {
            if (frame.Data is not null)
                ArrayPool<byte>.Shared.Return(frame.Data);
            return;
        }
        this._readable.NotifyWaiters();
    }

    /// <summary>
    /// Waits for the next frame and frees its slot; <see langword="null"/> once the queue is closed and empty
    /// </summary>
    /// <param name="cancellation">Cancels the wait</param>
    /// <returns>The frame; <see langword="null"/> once the queue is closed and empty</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellation"/> was cancelled</exception>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<AudioOutbound?> ReadAsync(CancellationToken cancellation)
    {
        while (true)
        {
            // Taken before the queue is looked at: a frame queued from here on ends the wait below at once
            ulong seen = this._readable.Version;
            if (this._frames.Reader.TryRead(out AudioOutbound frame))
            {
                this.Unreserve();
                return frame;
            }
            if (this._frames.Reader.Completion.IsCompleted)
                return null;
            if (!await this._readable.WaitAsync(seen, cancellation))
                throw new OperationCanceledException(cancellation);
        }
    }

    /// <summary>
    /// Closes the queue: later frames are dropped
    /// </summary>
    public void Close()
    {
        this._frames.Writer.TryComplete();
        this._readable.NotifyWaiters();
    }

    /// <summary>
    /// Returns the buffers of the frames nobody will write
    /// </summary>
    public void Drain()
    {
        while (this._frames.Reader.TryRead(out AudioOutbound frame))
        {
            if (frame.Data is not null)
                ArrayPool<byte>.Shared.Return(frame.Data);
        }
    }

    #endregion
}

/// <summary>
/// A player with both connections, as the playback actors see it
/// </summary>
/// <param name="Identity">The player as the sources know it</param>
/// <param name="Generation">Distinguishes this connection from earlier ones of the same player</param>
/// <param name="Handle">The commands and audio towards the player</param>
internal sealed record ActivePlayer(PlayerIdentity Identity, ulong Generation, PlayerHandle Handle)
{
    /// <summary>
    /// The player id
    /// </summary>
    public string Id => this.Identity.Id;
}

/// <summary>
/// The active players, published on every change of the set
/// </summary>
/// <param name="Revision">Grows with every change</param>
/// <param name="Players">The active players, by id</param>
internal sealed record RegistrySnapshot(ulong Revision, IReadOnlyList<ActivePlayer> Players);

/// <summary>
/// A new subscription to a player's messages, with the recent messages its flow applied before it
/// </summary>
/// <param name="Events">The subscription</param>
/// <param name="Recent">The recent messages, in arrival order</param>
internal sealed record Resubscription(PlayerEvents Events, List<ControlMessage> Recent);

/// <summary>
/// What the status of a prepared epoch is reported against
/// </summary>
/// <param name="Format">The format of the epoch</param>
/// <param name="TotalGranted">The credit granted to the epoch so far</param>
internal sealed record EpochReporting(AudioFormat Format, ulong TotalGranted);

/// <summary>
/// Sends commands and audio to one connected player, each checked against its outbound flow
/// </summary>
internal sealed class PlayerHandle
{
    #region Fields

    /// <summary>
    /// The session of the player
    /// </summary>
    private readonly SessionId _session;

    /// <summary>
    /// The queue towards the control connection
    /// </summary>
    private ChannelWriter<ControlMessage> _control;

    /// <summary>
    /// The queue towards the audio connection
    /// </summary>
    private AudioQueue _audio;

    /// <summary>
    /// The messages the player sends
    /// </summary>
    private readonly EventBroadcast _events;

    /// <summary>
    /// The outbound flow every command and block is checked against
    /// </summary>
    private readonly SendFlow _flow;

    /// <summary>
    /// Ends the player's connections
    /// </summary>
    private readonly CancellationTokenSource _cancel;

    /// <summary>
    /// The log of the feeds
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// The handle of a session, its queues and its flow; <paramref name="cancel"/> ends the connections
    /// </summary>
    /// <param name="session">The session of the player</param>
    /// <param name="control">The queue towards the control connection</param>
    /// <param name="audio">The queue towards the audio connection</param>
    /// <param name="events">The messages the player sends</param>
    /// <param name="flow">The outbound flow every command and block is checked against</param>
    /// <param name="cancel">Ends the player's connections</param>
    /// <param name="logger">The log of the feeds</param>
    public PlayerHandle(
        SessionId session,
        ChannelWriter<ControlMessage> control,
        AudioQueue audio,
        EventBroadcast events,
        SendFlow flow,
        CancellationTokenSource cancel,
        ILogger logger)
    {
        this._session = session;
        this._control = control;
        this._audio = audio;
        this._events = events;
        this._flow = flow;
        this._cancel = cancel;
        this._logger = logger;
        // A sender waiting for a slot learns of the disconnect at once
        cancel.Token.UnsafeRegister(static handle => ((PlayerHandle)handle!)._audio.WakeWaiters(), this);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The formats the player accepts now
    /// </summary>
    /// <returns>The capabilities of the player</returns>
    public Capabilities Capabilities()
    {
        lock (this._flow.Gate)
        {
            return this._flow.Capabilities;
        }
    }

    /// <summary>
    /// The format and granted credit of <paramref name="epoch"/>, once prepared
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <returns>The format and granted credit; <see langword="null"/> when <paramref name="epoch"/> is not the current epoch or is not prepared</returns>
    public EpochReporting? ReportingState(WireU64 epoch)
    {
        lock (this._flow.Gate)
        {
            EpochState? state = this._flow.Epoch;
            if (state is null || !state.Prepared || state.Epoch != epoch.Value)
                return null;
            return new EpochReporting(state.Format, state.TotalGranted);
        }
    }

    /// <summary>
    /// The player's jiffies at this instant, from the model of its clock
    /// </summary>
    /// <returns>The player's jiffies</returns>
    public uint PlayerJiffies()
    {
        lock (this._flow.Gate)
        {
            return this._flow.Clock.Now();
        }
    }

    /// <summary>
    /// Tells the player whether the levels it takes on its device go back to the music server:
    /// <paramref name="returns"/> with an active control of the music server, whose <paramref name="curve"/> gives the
    /// gains of those levels
    /// </summary>
    /// <param name="returns">Whether the levels go back to the music server</param>
    /// <param name="curve">The volume curve of the music server</param>
    /// <exception cref="PlayerHandleException">The command cannot be sent</exception>
    public void MusicServerVolume(bool returns, VolumeCurve curve)
    {
        lock (this._flow.Gate)
        {
            this._flow.VolumeCurve = curve;
        }

        this.SendCommand(new ControlMessage.MusicServerVolume { Session = this._session, Returns = returns });
    }

    /// <summary>
    /// The gain the music server takes for a neutral volume the player reported, on the curve
    /// <see cref="MusicServerVolume"/> set: only the actor of a player joined to a music server asks for it
    /// </summary>
    /// <param name="neutralVolume">The neutral volume</param>
    /// <returns>The Q16.16 gain</returns>
    public int DeviceGain(int neutralVolume)
    {
        lock (this._flow.Gate)
        {
            return this._flow.VolumeCurve!.GainForVolume(neutralVolume);
        }
    }

    /// <summary>
    /// The epoch number after the last one prepared
    /// </summary>
    /// <returns>The epoch number</returns>
    /// <exception cref="PlayerHandleException"><see cref="HandleError.Overflow"/> past the last number</exception>
    public ulong NextEpoch()
    {
        lock (this._flow.Gate)
        {
            return this._flow.LastEpoch == ulong.MaxValue
                ? throw PlayerHandleException.Of(HandleError.Overflow)
                : this._flow.LastEpoch + 1;
        }
    }

    /// <summary>
    /// Ends the player's connections
    /// </summary>
    public void Disconnect() => this._cancel.Cancel();

    /// <summary>
    /// Subscribes to the messages the player sends from now on; <paramref name="wake"/>, when given, is the
    /// <see cref="Notify"/> the subscription wakes, shared with other waits of the same task
    /// </summary>
    /// <param name="wake">The <see cref="Notify"/> the subscription wakes</param>
    /// <returns>The subscription</returns>
    public PlayerEvents Subscribe(Notify? wake = null) => new PlayerEvents(this._events, this._events.Tail, wake ?? new Notify());

    /// <summary>
    /// Subscribes to the messages the player sends from now on, recovering from a lag; see <see cref="PlayerFeed"/>.
    /// <paramref name="wake"/>, when given, is the <see cref="Notify"/> the feed wakes, shared with other waits of the
    /// same task.
    /// </summary>
    /// <param name="wake">The <see cref="Notify"/> the feed wakes</param>
    /// <returns>The feed</returns>
    public PlayerFeed Feed(Notify? wake = null)
    {
        Notify notify = wake ?? new Notify();
        return new PlayerFeed(this, this.Subscribe(notify), notify, this._logger);
    }

    /// <summary>
    /// A feed as <see cref="Feed(Notify?)"/>, with the level the player last took on its device before it, in this
    /// connection or an earlier one, until <see cref="PlayerRegistry.ClearDeviceVolumeAsync"/> forgets it. A later
    /// level is a message of the feed: each comes one way or the other
    /// </summary>
    /// <param name="wake">The <see cref="Notify"/> the feed wakes</param>
    /// <param name="deviceVolume">The device level; <see langword="null"/> when there is none</param>
    /// <returns>The feed</returns>
    public PlayerFeed Feed(Notify wake, out PendingVolume? deviceVolume)
    {
        lock (this._flow.Gate)
        {
            deviceVolume = this._flow.PendingVolume;
            return this.Feed(wake);
        }
    }

    /// <summary>
    /// A new subscription with the recent messages the flow has applied before it. The flow applies a message before
    /// it is published, so every message is either among these or published to the new subscription, or both.
    /// The subscription wakes <paramref name="wake"/>.
    /// </summary>
    /// <param name="wake">The <see cref="Notify"/> the subscription wakes</param>
    /// <returns>The subscription and the recent messages</returns>
    public Resubscription Resubscribe(Notify wake)
    {
        lock (this._flow.Gate)
        {
            return new Resubscription(this.Subscribe(wake), this._flow.Recent.Snapshot());
        }
    }

    /// <summary>
    /// Sends <c>Prepare</c>, returning a subscription taken before it so that the reply cannot be missed
    /// </summary>
    /// <param name="epoch">The epoch to open</param>
    /// <param name="format">The format of its audio</param>
    /// <param name="startPosition">The position of the first audio block</param>
    /// <param name="latencyUnits">The common delay of the DSP chain, in output units</param>
    /// <param name="processing">Identifies the conversion and the profile the epoch is processed with</param>
    /// <returns>The subscription taken before <c>Prepare</c></returns>
    /// <exception cref="PlayerHandleException">The command cannot be sent</exception>
    public PlayerEvents Prepare(WireU64 epoch, AudioFormat format, WireU64 startPosition, WireU64 latencyUnits, WireU64 processing)
    {
        PlayerEvents events = this.Subscribe();
        this.SendCommand(new ControlMessage.Prepare
        {
            Session = this._session,
            Epoch = epoch,
            Format = format,
            StartPosition = startPosition,
            LatencyUnits = latencyUnits,
            Processing = processing,
            CodecDelayUnits = PipelineFormat.CodecDelay(format),
        });
        return events;
    }

    /// <summary>
    /// Sends <c>Start</c>
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <exception cref="PlayerHandleException">The command cannot be sent</exception>
    public void Start(WireU64 epoch) => this.SendCommand(new ControlMessage.Start { Session = this._session, Epoch = epoch });

    /// <summary>
    /// Sends <c>Pause</c>
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <exception cref="PlayerHandleException">The command cannot be sent</exception>
    public void Pause(WireU64 epoch) => this.SendCommand(new ControlMessage.Pause { Session = this._session, Epoch = epoch });

    /// <summary>
    /// Sends <c>Resume</c>
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <exception cref="PlayerHandleException">The command cannot be sent</exception>
    public void Resume(WireU64 epoch) => this.SendCommand(new ControlMessage.Resume { Session = this._session, Epoch = epoch });

    /// <summary>
    /// Sends <c>PauseFor</c> and returns its command id
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <param name="durationMs">The length of the pause, in milliseconds</param>
    /// <returns>The command id</returns>
    /// <exception cref="PlayerHandleException">The command cannot be sent</exception>
    public WireU64 PauseFor(WireU64 epoch, uint durationMs) => this.SendFiniteControl(epoch, commandId =>
        new ControlMessage.PauseFor { Session = this._session, Epoch = epoch, CommandId = commandId, DurationMs = durationMs });

    /// <summary>
    /// Sends <c>Skip</c> and returns its command id
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <param name="durationMs">The output to skip, in milliseconds</param>
    /// <returns>The command id</returns>
    /// <exception cref="PlayerHandleException">The command cannot be sent</exception>
    public WireU64 Skip(WireU64 epoch, uint durationMs) => this.SendFiniteControl(epoch, commandId =>
        new ControlMessage.Skip { Session = this._session, Epoch = epoch, CommandId = commandId, DurationMs = durationMs });

    /// <summary>
    /// Sends <c>ResumeAt</c> and returns its command id
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <param name="deadlineJiffies">The player clock at which the resume point is presented</param>
    /// <returns>The command id</returns>
    /// <exception cref="PlayerHandleException">The command cannot be sent</exception>
    public WireU64 ResumeAt(WireU64 epoch, uint deadlineJiffies) => this.SendFiniteControl(epoch, commandId =>
        new ControlMessage.ResumeAt { Session = this._session, Epoch = epoch, CommandId = commandId, DeadlineJiffies = deadlineJiffies });

    /// <summary>
    /// Sends <c>Flush</c>
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <exception cref="PlayerHandleException">The command cannot be sent</exception>
    public void Flush(WireU64 epoch) => this.SendCommand(new ControlMessage.Flush { Session = this._session, Epoch = epoch });

    /// <summary>
    /// Sends <c>Stop</c>
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <exception cref="PlayerHandleException">The command cannot be sent</exception>
    public void Stop(WireU64 epoch) => this.SendCommand(new ControlMessage.Stop { Session = this._session, Epoch = epoch });

    /// <summary>
    /// Sends <c>EndOfStream</c>
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <param name="nextSequence">The sequence after the last block</param>
    /// <param name="endPosition">The unit after the last block</param>
    /// <exception cref="PlayerHandleException">The command cannot be sent</exception>
    public void EndOfStream(WireU64 epoch, WireU64 nextSequence, WireU64 endPosition) => this.SendCommand(new ControlMessage.EndOfStream
    {
        Session = this._session,
        Epoch = epoch,
        NextSequence = nextSequence,
        EndPosition = endPosition,
    });

    /// <summary>
    /// Sends <c>Volume</c>
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <param name="leftGainQ16_16">The left gain in Q16.16</param>
    /// <param name="rightGainQ16_16">The right gain in Q16.16</param>
    /// <param name="neutralVolume">Where the volume of the music server lies on its scale, from 0 to 100</param>
    /// <param name="fixedLevel">The music server holds the output level fixed</param>
    /// <param name="reported">The volume is the one the music server took for the neutral volume the player reported last</param>
    /// <exception cref="PlayerHandleException">The command cannot be sent</exception>
    public void Volume(WireU64 epoch, int leftGainQ16_16, int rightGainQ16_16, int neutralVolume, bool fixedLevel, bool reported) =>
        this.SendCommand(new ControlMessage.Volume
        {
            Session = this._session,
            Epoch = epoch,
            LeftGainQ16_16 = leftGainQ16_16,
            RightGainQ16_16 = rightGainQ16_16,
            NeutralVolume = neutralVolume,
            Fixed = fixedLevel,
            Reported = reported,
        });

    /// <summary>
    /// Queues an audio block once the audio queue has room and the player has granted credit for it. The send takes
    /// over the buffer of <paramref name="block"/>, whatever the outcome. A wait for room is woken through
    /// <paramref name="wake"/>, which no other wait of the caller may use meanwhile.
    /// </summary>
    /// <param name="block">The audio block</param>
    /// <param name="wake">Wakes the wait for room in the audio queue</param>
    /// <param name="trackCancel">Cancels the send</param>
    /// <exception cref="PlayerHandleException">
    /// <see cref="HandleError.Cancelled"/> when <paramref name="trackCancel"/> fires, or why the block cannot be sent
    /// </exception>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public async ValueTask SendAudioAsync(AudioBlock block, Notify wake, CancellationToken trackCancel)
    {
        bool owned = true;
        try
        {
            // Credit bounds the bytes in flight and the queue the frames. The slot is awaited without the flow lock,
            // so the writer and Stop/Flush can proceed meanwhile. A slot of the queue of connections a resumed player
            // left is given back, and the block waits for one in the new queue
            while (owned)
            {
                AudioQueue audio;
                while (true)
                {
                    ulong seen = wake.Version;
                    audio = Volatile.Read(ref this._audio);
                    if (audio.TryReserve(wake))
                        break;
                    // Checked once the wait is registered: a disconnect or a cancellation after this point wakes it
                    if (this.IsDisconnected)
                        throw PlayerHandleException.Of(HandleError.Disconnected);
                    if (trackCancel.IsCancellationRequested)
                        throw PlayerHandleException.Of(HandleError.Cancelled);
                    await wake.WaitAsync(seen, trackCancel);
                }
                try
                {
                    if (this.IsDisconnected)
                        throw PlayerHandleException.Of(HandleError.Disconnected);
                    if (trackCancel.IsCancellationRequested)
                        throw PlayerHandleException.Of(HandleError.Cancelled);
                    lock (this._flow.Gate)
                    {
                        if (audio != this._audio)
                        {
                            audio.Unreserve();
                            continue;
                        }
                        // The epoch or the credit may have changed during the wait. The flow keeps a block of a
                        // suspended player for the resume: the closed queue drops it, and its slot stays taken, so the
                        // blocks wait for the resume once every slot is taken
                        HandleError? error = this._flow.AcceptAudio(block, out AudioHeader header);
                        if (error.HasValue)
                            throw PlayerHandleException.Of(error.Value);
                        owned = false;
                        audio.Write(new AudioOutbound(null, header, block.Data, block.Length));
                    }
                }
                catch
                {
                    audio.Unreserve();
                    throw;
                }
            }
        }
        finally
        {
            if (owned)
                ArrayPool<byte>.Shared.Return(block.Data);
        }
    }

    /// <summary>
    /// Waits for <c>Prepared</c> of <paramref name="epoch"/> in <paramref name="requestedFormat"/>
    /// </summary>
    /// <param name="events">The subscription taken before Prepare</param>
    /// <param name="epoch">The epoch prepared</param>
    /// <param name="requestedFormat">The format of the Prepare</param>
    /// <param name="cancellation">Cancels the wait</param>
    /// <exception cref="PlayerHandleException">The player failed the epoch, or disconnected</exception>
    public async Task WaitPreparedAsync(PlayerEvents events, WireU64 epoch, AudioFormat requestedFormat, CancellationToken cancellation)
    {
        while (true)
        {
            ControlMessage message;
            try
            {
                message = await events.RecvAsync(cancellation);
            }
            catch (PlayerHandleException error)
            {
                if (error.Error != HandleError.EventLagged)
                    throw;
                // The lost messages may hold the reply, which the flow has already applied: a failed Prepare clears
                // the epoch
                lock (this._flow.Gate)
                {
                    EpochState? state = this._flow.CurrentEpoch(epoch);
                    if (state is null)
                        throw PlayerHandleException.Of(HandleError.StaleEpoch);
                    if (state.Prepared)
                        return;
                }
                continue;
            }
            switch (message)
            {
                case ControlMessage.Prepared prepared when prepared.Epoch == epoch && prepared.Format == requestedFormat:
                    return;
                case ControlMessage.PrepareFailed failed when failed.Epoch == epoch:
                    throw PlayerHandleException.PrepareFailed(failed.Code, failed.Message);
                case ControlMessage.Error error when error.Fatal && error.Epoch == epoch:
                    throw PlayerHandleException.RemoteError(error.Code, error.Message);
            }
        }
    }

    /// <summary>
    /// Whether the player has already granted credit up to <paramref name="requiredTotal"/>
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <param name="requiredTotal">The bytes the audio needs granted since the start of the epoch</param>
    /// <returns>Whether the credit is granted</returns>
    public bool HasCredit(WireU64 epoch, WireU64 requiredTotal)
    {
        lock (this._flow.Gate)
        {
            return this._flow.HasCredit(epoch, requiredTotal, out bool granted) is null && granted;
        }
    }

    /// <summary>
    /// Whether the player has granted credit up to <paramref name="requiredTotal"/>, after taking the messages
    /// received meanwhile. When it has not, the next message wakes the <see cref="Notify"/> of
    /// <paramref name="events"/>.
    /// </summary>
    /// <param name="events">The subscription that wakes the wait</param>
    /// <param name="epoch">The epoch</param>
    /// <param name="requiredTotal">The bytes the audio needs granted since the start of the epoch</param>
    /// <returns>Whether the credit is granted</returns>
    /// <exception cref="PlayerHandleException">The epoch ended or failed, or the player disconnected</exception>
    public bool TryCredit(PlayerEvents events, WireU64 epoch, WireU64 requiredTotal)
    {
        while (true)
        {
            lock (this._flow.Gate)
            {
                HandleError? error = this._flow.HasCredit(epoch, requiredTotal, out bool granted);
                if (error.HasValue)
                    throw PlayerHandleException.Of(error.Value);
                if (granted)
                    return true;
            }
            // The credit lives in the flow; events only wake the wait. An epoch that idles (source finished, next
            // track not yet queued, pause) falls behind on them, and the credit check above stays exact.
            switch (events.TryRecv(out ulong lagged))
            {
                case null when lagged > 0:
                    continue;
                case null:
                    return false;
                case ControlMessage.PrepareFailed failed when failed.Epoch == epoch:
                    throw PlayerHandleException.PrepareFailed(failed.Code, failed.Message);
                case ControlMessage.Error error when error.Fatal && error.Epoch == epoch:
                    throw PlayerHandleException.RemoteError(error.Code, error.Message);
            }
        }
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// Forgets the device gains <paramref name="left"/>, <paramref name="right"/> once the source holds them; newer
    /// device gains are kept. Returns whether it forgot them.
    /// </summary>
    /// <param name="left">The left gain the source holds</param>
    /// <param name="right">The right gain the source holds</param>
    /// <returns>Whether it forgot them</returns>
    internal bool ForgetDeviceVolume(int left, int right)
    {
        lock (this._flow.Gate)
        {
            if (this._flow.PendingVolume is not PendingVolume pending || pending.Left != left || pending.Right != right)
                return false;
            this._flow.PendingVolume = null;
            if (this._flow.Recent.DeviceVolume?.Message is ControlMessage.DeviceVolumeChanged changed && changed.NeutralVolume == pending.NeutralVolume)
                this._flow.Recent.DeviceVolume = null;
            return true;
        }
    }

    /// <summary>
    /// Closes the audio queue: later blocks are dropped and their buffers returned
    /// </summary>
    internal void CloseAudio() => this._audio.Close();

    /// <summary>
    /// Suspends the session of a player that lost its connections: commands change its state and are not sent, and
    /// the player may never answer those already sent; under the lock of the flow
    /// </summary>
    internal void Suspend()
    {
        this._flow.Suspended = true;
        this.SettleOutstanding();
    }

    /// <summary>
    /// Moves the session to the queues of the connections of a resumed player; under the lock of the flow. A block
    /// waiting for room in the queue of the lost connection goes to the new one
    /// </summary>
    /// <param name="control">The queue towards the new control connection</param>
    /// <param name="audio">The queue towards the new audio connection</param>
    internal void Attach(ChannelWriter<ControlMessage> control, AudioQueue audio)
    {
        AudioQueue lost = this._audio;
        this._control = control;
        Volatile.Write(ref this._audio, audio);
        lost.WakeWaiters();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Sends a command the player acknowledges with <c>ControlResult</c>, built by <paramref name="make"/> with the
    /// next command id
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <param name="make">Builds the command from its id</param>
    /// <returns>The command id</returns>
    private WireU64 SendFiniteControl(WireU64 epoch, Func<WireU64, ControlMessage> make)
    {
        if (this.IsDisconnected)
            throw PlayerHandleException.Of(HandleError.Disconnected);
        lock (this._flow.Gate)
        {
            HandleError? error = this._flow.NextCommandId(epoch, out WireU64 commandId);
            if (error.HasValue)
                throw PlayerHandleException.Of(error.Value);
            this.Dispatch(make(commandId));
            return commandId;
        }
    }

    /// <summary>
    /// Sends a command once the flow accepts it
    /// </summary>
    /// <param name="message">The command</param>
    private void SendCommand(ControlMessage message)
    {
        if (this.IsDisconnected)
            throw PlayerHandleException.Of(HandleError.Disconnected);
        lock (this._flow.Gate)
        {
            this.Dispatch(message);
        }
    }

    /// <summary>
    /// Validates <paramref name="message"/> against the flow, queues it and applies it once queued; under the flow lock
    /// </summary>
    /// <param name="message">The command</param>
    private void Dispatch(ControlMessage message)
    {
        HandleError? error = this._flow.ValidateCommand(this._session, message, out FlowAction action);
        if (error.HasValue)
            throw PlayerHandleException.Of(error.Value);
        if (this._flow.Suspended)
        {
            this._flow.Apply(action);
            this.SettleOutstanding();
            return;
        }
        // The queue is closed when the player disconnects, and refuses while full otherwise
        if (!this._control.TryWrite(message))
            throw PlayerHandleException.Of(this.IsDisconnected ? HandleError.Disconnected : HandleError.QueueFull);
        this._flow.Apply(action);
    }

    /// <summary>
    /// Ends the commands with an id of a suspended session: a <c>PauseFor</c> or a <c>Skip</c> leaves no state and
    /// completes, a <c>ResumeAt</c> leaves the epoch playing and applies. The result of a command the player has not
    /// reported applied goes to the subscribers as if the player sent it
    /// </summary>
    private void SettleOutstanding()
    {
        foreach (OutstandingControl control in this._flow.TakeOutstanding())
        {
            if (control.Applied)
                continue;
            ControlMessage.ControlResult result = new ControlMessage.ControlResult
            {
                Session = this._session,
                Epoch = new WireU64(control.Epoch),
                CommandId = new WireU64(control.CommandId),
                Phase = control.Kind == FiniteKind.ResumeAt ? ControlPhase.Applied : ControlPhase.Completed,
                Position = default,
                PositionQuality = PositionQuality.Unavailable,
            };
            this._flow.Recent.Record(result);
            this._events.Send(result);
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// Held while a forgotten device volume is cleared from the store; see <see cref="SendFlow.VolumeWrites"/>
    /// </summary>
    internal SemaphoreSlim VolumeWrites => this._flow.VolumeWrites;

    /// <summary>
    /// Whether the player's connections are gone
    /// </summary>
    public bool IsDisconnected => this._cancel.IsCancellationRequested;

    #endregion
}
