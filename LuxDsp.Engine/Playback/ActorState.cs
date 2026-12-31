// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Players;
using LuxDsp.Engine.SignalPath;
using LuxDsp.Engine.Sources;
using LuxDsp.Sources;
using LuxHPA.Protocol.Messages;
using System.Threading.Channels;

namespace LuxDsp.Engine.Playback;

/// <summary>
/// What tracks that can follow each other in a stream share
/// </summary>
/// <param name="Profile">The profile the chain applies</param>
/// <param name="Identity">Identifies the chain</param>
/// <param name="Front">The front the chain reads</param>
/// <param name="Output">The format the player receives</param>
/// <param name="Stage">How the front becomes the output</param>
internal sealed record Compatibility(ProfileAssignment? Profile, string Identity, Front Front, AudioFormat Output, Stage Stage)
{
    #region Public methods

    /// <summary>
    /// What <paramref name="plan"/>, resolved with <paramref name="profile"/>, asks of the tracks that join it
    /// </summary>
    /// <param name="profile">The profile the plan was resolved with</param>
    /// <param name="plan">The plan of the chain</param>
    /// <returns>What the tracks that join the stream share</returns>
    public static Compatibility Of(ProfileAssignment? profile, StreamPlan plan) =>
        new Compatibility(profile, plan.Identity, plan.Front, plan.Output, plan.Stage);

    /// <summary>
    /// Whether a track of <paramref name="format"/> can join the stream: a declared format joins only a stream of the
    /// same front
    /// </summary>
    /// <param name="format">The format of the track</param>
    /// <returns>Whether the track can join the stream</returns>
    public bool Accepts(SourceFormat format)
    {
        if (format is SourceFormat.Pcm pcm)
            return this.Front == new Front.Pcm(pcm.Layout.Rate);
        if (format is SourceFormat.RawDsd dsd)
            return this.Front == new Front.Dsd(dsd.BitRateHz);
        if (format == SourceFormat.Dsd)
            return this.Front is Front.Dsd;
        return this.Front is Front.Pcm;
    }

    #endregion
}

/// <summary>
/// The plan of a chain, with the impulse leases it holds until the stream lets it go
/// </summary>
/// <param name="Plan">The plan</param>
/// <param name="Leases">The impulse leases of the plan, if it reads impulses</param>
internal sealed record PlannedStream(StreamPlan Plan, ImpulseResolver? Leases);

/// <summary>
/// What the signal path shows for a chain
/// </summary>
internal sealed class Signal
{
    #region Public methods

    /// <summary>
    /// The path of <paramref name="plan"/> after <paramref name="source"/>
    /// </summary>
    /// <param name="source">The source and its reading up to the front</param>
    /// <param name="plan">The plan of the chain</param>
    /// <param name="engine">The SoX build that runs the chain</param>
    /// <param name="bitPerfect">Whether the chain plays bit-perfect</param>
    /// <returns>The signal path of the chain</returns>
    public static Signal Of(List<SignalStep> source, StreamPlan plan, Backend engine, bool bitPerfect)
    {
        LatencyPresence? latency = null;
        if (plan.DeclaredLatency is ChainLatency declared)
            latency = new LatencyPresence(declared.Samples, declared.RateHz, declared.Samples * 1000.0 / declared.RateHz);

        return new Signal
        {
            Source = source,
            Chain = plan.Steps,
            Latency = latency,
            CompiledHash = plan.Identity,
            Engine = engine,
            BitPerfect = bitPerfect,
        };
    }

    /// <summary>
    /// The source of <paramref name="trackId"/>, which has started playing, replaces the current one
    /// </summary>
    /// <param name="trackId">The track that started</param>
    /// <returns>Whether the track joined the stream</returns>
    public bool StartTrack(ulong trackId)
    {
        int index = this.Joined.FindIndex(joined => joined.TrackId == trackId);
        if (index < 0)
            return false;

        this.Source = this.Joined[index].Steps;
        this.Joined.RemoveRange(0, index + 1);
        return true;
    }

    /// <summary>
    /// The server segment for <paramref name="epoch"/>, which delivers <paramref name="output"/> to the player, with
    /// the measurements of the stream
    /// </summary>
    /// <param name="epoch">The epoch the chain plays in</param>
    /// <param name="output">The format the player receives</param>
    /// <param name="meters">The measurements of the stream</param>
    /// <returns>The signal path the player card shows</returns>
    public SignalPathPresence Presence(WireU64 epoch, AudioFormat output, StreamMeters meters)
    {
        List<SignalStep> steps = new List<SignalStep>(this.Source.Count + this.Chain.Count + 1);
        steps.AddRange(this.Source);
        StepRange chain = new StepRange(steps.Count, steps.Count + this.Chain.Count);
        steps.AddRange(this.Chain);
        // The write step, the last of the chain, stands for the process of the epoch
        if (this.Command is IReadOnlyList<string> command)
            steps[chain.End - 1] = steps[chain.End - 1] with { Command = command };
        steps.Add(SignalPaths.TransportStep(output, this.Chain));
        return new SignalPathPresence(epoch.Value, output, steps, this.Latency, this.CompiledHash, chain, this.Engine, this.BitPerfect, meters);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The source and its reading up to the front, of the playing track
    /// </summary>
    public required List<SignalStep> Source { get; set; }

    /// <summary>
    /// The sources of the tracks that joined the stream and have not started playing yet, in track order
    /// </summary>
    public List<JoinedSource> Joined { get; set; } = new List<JoinedSource>();

    /// <summary>
    /// The stages of the epoch's chain
    /// </summary>
    public required List<SignalStep> Chain { get; init; }

    /// <summary>
    /// The command line the chain runs with in the prepared epoch; <see langword="null"/> before the epoch is prepared
    /// and for native DSD
    /// </summary>
    public IReadOnlyList<string>? Command { get; set; }

    /// <summary>
    /// The latency the chain declares, see <see cref="StreamPlan.DeclaredLatency"/>
    /// </summary>
    public required LatencyPresence? Latency { get; init; }

    /// <summary>
    /// Identifies the compiled chain
    /// </summary>
    public required string CompiledHash { get; init; }

    /// <summary>
    /// The SoX build that runs the chain
    /// </summary>
    public required Backend Engine { get; init; }

    /// <summary>
    /// The player asks for bit-perfect and the plan neither converts the rate nor runs effects
    /// </summary>
    public required bool BitPerfect { get; init; }

    #endregion
}

/// <summary>
/// The source of a track that joined the stream and has not started playing yet
/// </summary>
/// <param name="TrackId">The track</param>
/// <param name="Steps">The source and its reading up to the front</param>
internal sealed record JoinedSource(ulong TrackId, List<SignalStep> Steps);

/// <summary>
/// The last position the player observed, from which the position at a later instant is estimated
/// </summary>
/// <param name="Epoch">The epoch observed</param>
/// <param name="Position">The position observed</param>
/// <param name="ObservedJiffies">The player clock at the observation</param>
/// <param name="Running">The output is running: the position grows with time</param>
/// <param name="RateHz">Units per second of the output</param>
internal readonly record struct Live(WireU64 Epoch, ulong Position, uint ObservedJiffies, bool Running, uint RateHz);

/// <summary>
/// The impulse leases of the plans a stream holds: the plan it plays with, and the plan of a swap it has not taken
/// yet. Each set is released when the stream lets its plan go.
/// </summary>
internal sealed class StreamLeases
{
    #region Fields

    /// <summary>
    /// Guards the leases
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The leases of the plan the stream plays with
    /// </summary>
    private ImpulseResolver? _current;

    /// <summary>
    /// The leases of the plan of the swap to its epoch, until the swap is taken or dropped
    /// </summary>
    private PendingLeases? _pending;

    /// <summary>
    /// The stream has ended: later leases are released at once
    /// </summary>
    private bool _ended;

    #endregion

    #region Constructor

    /// <summary>
    /// The leases of a stream that plays with the plan <paramref name="current"/> belongs to
    /// </summary>
    /// <param name="current">The leases of the first plan</param>
    public StreamLeases(ImpulseResolver? current)
    {
        this._current = current;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Holds the leases of the plan of a swap to <paramref name="epoch"/>, before the swap is requested
    /// </summary>
    /// <param name="epoch">The epoch of the swap</param>
    /// <param name="leases">The leases of the plan of the swap</param>
    public void Queue(WireU64 epoch, ImpulseResolver? leases)
    {
        if (leases is null)
            return;

        lock (this._gate)
        {
            if (!this._ended)
            {
                this._pending = new PendingLeases(epoch, leases);
                return;
            }
        }
        leases.Dispose();
    }

    /// <summary>
    /// The swap to <paramref name="epoch"/> was not requested or not taken: its plan is gone
    /// </summary>
    /// <param name="epoch">The epoch of the swap</param>
    public void Drop(WireU64 epoch)
    {
        ImpulseResolver? dropped = null;
        lock (this._gate)
        {
            if (this._pending is PendingLeases pending && pending.Epoch == epoch)
            {
                dropped = pending.Leases;
                this._pending = null;
            }
        }
        dropped?.Dispose();
    }

    /// <summary>
    /// The stream plays <paramref name="epoch"/>: when it is the swapped one, the plan before it is gone
    /// </summary>
    /// <param name="epoch">The epoch the stream plays</param>
    public void Promote(WireU64 epoch)
    {
        ImpulseResolver? dropped = null;
        lock (this._gate)
        {
            if (this._pending is PendingLeases pending && pending.Epoch == epoch)
            {
                dropped = this._current;
                this._current = pending.Leases;
                this._pending = null;
            }
        }
        dropped?.Dispose();
    }

    /// <summary>
    /// The stream has ended: every plan it held is gone, and later ones are released at once
    /// </summary>
    public void End()
    {
        ImpulseResolver? current;
        ImpulseResolver? pending;
        lock (this._gate)
        {
            this._ended = true;
            current = this._current;
            pending = this._pending?.Leases;
            this._current = null;
            this._pending = null;
        }
        current?.Dispose();
        pending?.Dispose();
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// The leases of the plan of a swap not taken yet
    /// </summary>
    /// <param name="Epoch">The epoch of the swap</param>
    /// <param name="Leases">The leases of its plan</param>
    private sealed record PendingLeases(WireU64 Epoch, ImpulseResolver Leases);

    #endregion
}

/// <summary>
/// The stream of the current track, and what a new chain for it needs
/// </summary>
internal sealed class StreamState
{
    /// <summary>
    /// The actor's side of the stream
    /// </summary>
    public required StreamHandle Handle { get; init; }

    /// <summary>
    /// What a track must share with the stream to join it
    /// </summary>
    public required Compatibility Compatibility { get; set; }

    /// <summary>
    /// What the signal path shows
    /// </summary>
    public required Signal Signal { get; set; }

    /// <summary>
    /// The source the conversion sees
    /// </summary>
    public required Source Source { get; init; }

    /// <summary>
    /// The impulse leases of the plans of the stream
    /// </summary>
    public required StreamLeases Leases { get; init; }
}

/// <summary>
/// The state of the replacement of the chain of the playing stream
/// </summary>
internal enum SwapState
{
    /// <summary>
    /// No replacement
    /// </summary>
    None,

    /// <summary>
    /// The player settings may have changed
    /// </summary>
    Wanted,

    /// <summary>
    /// The stream was asked to continue with another chain
    /// </summary>
    InFlight,
}

/// <summary>
/// What the stream plays with once the swap happens
/// </summary>
/// <param name="Compatibility">What the new chain asks of the tracks that join it</param>
/// <param name="Signal">What the signal path shows of it</param>
/// <param name="Setup">The player settings it comes from</param>
internal sealed record SwappedChain(Compatibility Compatibility, Signal Signal, TrackSetup Setup);

/// <summary>
/// The kind of a control that the player completes later
/// </summary>
internal enum FiniteControl
{
    /// <summary>
    /// A pause for some milliseconds
    /// </summary>
    PauseFor,

    /// <summary>
    /// A skip of some milliseconds of audio
    /// </summary>
    Skip,

    /// <summary>
    /// A resume at a player clock value
    /// </summary>
    ResumeAt,
}

/// <summary>
/// The kinds of transport control
/// </summary>
internal enum TransportKind
{
    /// <summary>
    /// A pause
    /// </summary>
    Pause,

    /// <summary>
    /// A skip
    /// </summary>
    Skip,

    /// <summary>
    /// A resume
    /// </summary>
    Resume,
}

/// <summary>
/// A transport control from the session; a pause or resume with 0 takes effect at once, the others after their
/// milliseconds or at their jiffies
/// </summary>
/// <param name="Kind">The control</param>
/// <param name="Value">Its milliseconds, or the jiffies of a resume</param>
internal readonly record struct Transport(TransportKind Kind, uint Value)
{
    #region Public methods

    /// <summary>
    /// Sends the control to <paramref name="player"/> for <paramref name="epoch"/>, recording a finite one in
    /// <paramref name="finite"/>
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="epoch">The epoch the control applies to</param>
    /// <param name="finite">The finite controls whose result is awaited, by command id</param>
    /// <exception cref="InvalidOperationException">The player refused the command</exception>
    public void Send(PlayerHandle player, WireU64 epoch, Dictionary<ulong, FiniteControl> finite)
    {
        try
        {
            switch (this.Kind)
            {
                case TransportKind.Pause:
                    if (this.Value == 0)
                    {
                        player.Pause(epoch);
                    }
                    else
                    {
                        finite[player.PauseFor(epoch, this.Value).Value] = FiniteControl.PauseFor;
                    }
                    break;
                case TransportKind.Skip:
                    finite[player.Skip(epoch, this.Value).Value] = FiniteControl.Skip;
                    break;
                default:
                    if (this.Value == 0)
                    {
                        player.Resume(epoch);
                    }
                    else
                    {
                        finite[player.ResumeAt(epoch, this.Value).Value] = FiniteControl.ResumeAt;
                    }
                    break;
            }
        }
        catch (PlayerHandleException error)
        {
            throw PlayerActor.HandleFailure(error);
        }
    }

    #endregion
}

/// <summary>
/// How the current track is ended on the player
/// </summary>
internal enum TrackTerminal
{
    /// <summary>
    /// <c>Flush</c>
    /// </summary>
    Flush,

    /// <summary>
    /// <c>Stop</c>
    /// </summary>
    Stop,
}

/// <summary>
/// The track that owns the player: the stream it opened and what the actor tracks of it
/// </summary>
internal sealed class CurrentTrack
{
    #region Constants

    /// <summary>
    /// Transport controls held until the player has prepared the epoch
    /// </summary>
    private const int DeferredControls = 32;

    #endregion

    #region Public methods

    /// <summary>
    /// Closes the stream after the tracks it has: the player then drains and ends the epoch
    /// </summary>
    /// <exception cref="InvalidOperationException">The stream refused it</exception>
    public void FinishStream()
    {
        if (this.Stream is StreamState state && !this.Finishing)
        {
            state.Handle.Finish();
            this.Finishing = true;
        }
    }

    /// <summary>
    /// Sends a transport control, or holds it until the player has prepared the epoch
    /// </summary>
    /// <param name="control">The control</param>
    /// <param name="player">The player</param>
    /// <param name="finite">The finite controls whose result is awaited, by command id</param>
    /// <exception cref="InvalidOperationException">The player refused it, or too many controls wait</exception>
    public void Transport(Transport control, PlayerHandle player, Dictionary<ulong, FiniteControl> finite)
    {
        if (control.Kind == TransportKind.Pause && control.Value == 0)
        {
            this.Running = false;
        }
        else if (control.Kind == TransportKind.Resume)
        {
            this.Running = true;
        }
        if (control.Kind != TransportKind.Skip)
            this.TimedResume = control.Kind == TransportKind.Resume && control.Value != 0 ? control : null;

        if (this.Prepared)
        {
            control.Send(player, this.Epoch, finite);
            return;
        }

        if (this.DeferredControlQueue.Count == DeferredControls)
            throw new InvalidOperationException("too many controls waiting for player preparation");

        this.DeferredControlQueue.Enqueue(control);
    }

    /// <summary>
    /// Stops the track task and waits for it within the cleanup budget and two seconds; past that it is left to stop
    /// on its own. Then lets the stream and the release go.
    /// </summary>
    /// <returns>A task that completes once the track is let go</returns>
    public async Task CancelAndJoinAsync()
    {
        await this.Cancel.CancelAsync();
        await this.Task.WaitAsync(PipelineProcess.ProcessCleanupBudget + TimeSpan.FromSeconds(2)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        this.Drop();
    }

    /// <summary>
    /// Ends the swap in flight, taken or refused by the stream at <paramref name="epoch"/>
    /// </summary>
    /// <param name="epoch">The epoch the stream swapped or refused to swap to</param>
    /// <returns>The chain of the swap when it is the one in flight; <see langword="null"/> otherwise</returns>
    public SwappedChain? EndSwap(WireU64 epoch)
    {
        SwapState state = this.Swap;
        WireU64 wanted = this.SwapEpoch;
        SwappedChain? chain = this.SwapChain;
        this.Swap = SwapState.None;
        this.SwapChain = null;
        if (state == SwapState.InFlight && wanted == epoch)
            return chain;

        return null;
    }

    /// <summary>
    /// Moves the track to <paramref name="epoch"/>, which the player has yet to prepare: it goes on there as the last
    /// control of the source left it
    /// </summary>
    /// <param name="epoch">The new epoch</param>
    public void MoveTo(WireU64 epoch)
    {
        this.Epoch = epoch;
        this.Prepared = false;
        this.StartsPrepared = this.Running && this.TimedResume is null;
        if (this.TimedResume is Transport timed)
            this.DeferredControlQueue.Enqueue(timed);
    }

    /// <summary>
    /// Lets the track go without waiting for its task: the task is cancelled, the stream and the release are let go
    /// </summary>
    public void Drop()
    {
        this.Cancel.Cancel();
        this.Stream?.Handle.Close();
        this.Release.TryComplete();
        if (this.Task.IsCompleted)
            this.Cancel.Dispose();
    }

    #endregion

    #region Properties

    /// <summary>
    /// The player epoch the stream plays in
    /// </summary>
    public required WireU64 Epoch { get; set; }

    /// <summary>
    /// The first epoch of the stream: its events and its reports carry it
    /// </summary>
    public required WireU64 StreamId { get; init; }

    /// <summary>
    /// The player settings the stream plays with
    /// </summary>
    public required TrackSetup Setup { get; set; }

    /// <summary>
    /// Releases the source to the track task, with its ICY metadata interval
    /// </summary>
    public required ChannelWriter<uint> Release { get; init; }

    /// <summary>
    /// Stops the track task
    /// </summary>
    public required CancellationTokenSource Cancel { get; init; }

    /// <summary>
    /// The track task
    /// </summary>
    public required Task Task { get; init; }

    /// <summary>
    /// The output position after the last block, once the stream has ended
    /// </summary>
    public WireU64? FinalPosition { get; set; }

    /// <summary>
    /// The player has prepared the current epoch
    /// </summary>
    public bool Prepared { get; set; }

    /// <summary>
    /// The source asks to start as soon as the player is ready
    /// </summary>
    public required bool Autoplay { get; init; }

    /// <summary>
    /// The player starts the current epoch as soon as it has prepared it
    /// </summary>
    public required bool StartsPrepared { get; set; }

    /// <summary>
    /// Started, or to start once prepared, and not paused since
    /// </summary>
    public required bool Running { get; set; }

    /// <summary>
    /// The resume at an instant the player has not reached yet
    /// </summary>
    public Transport? TimedResume { get; set; }

    /// <summary>
    /// The track failed
    /// </summary>
    public bool Failed { get; set; }

    /// <summary>
    /// Controls received before the player prepared the epoch
    /// </summary>
    public Queue<Transport> DeferredControlQueue { get; } = new Queue<Transport>();

    /// <summary>
    /// The requests of the tracks of the stream, by track id
    /// </summary>
    public required Dictionary<ulong, TrackRequest> Requests { get; init; }

    /// <summary>
    /// The request of the last track the player has reached, or of the first one
    /// </summary>
    public TrackRequest ReachedRequest => this.Requests[this.ReachedTrackId ?? 1];

    /// <summary>
    /// The byte counter of the source being read
    /// </summary>
    public TransportCounter? SourceBytes { get; set; }

    /// <summary>
    /// Byte counters of queued tracks, by track id, until they are read
    /// </summary>
    public Dictionary<ulong, TransportCounter> PendingSourceCounters { get; } = new Dictionary<ulong, TransportCounter>();

    /// <summary>
    /// The stream, once the track task has started it
    /// </summary>
    public StreamState? Stream { get; set; }

    /// <summary>
    /// Tracks of the stream whose source is not complete yet
    /// </summary>
    public HashSet<ulong> PendingSources { get; } = [1];

    /// <summary>
    /// The id of the next track that joins the stream
    /// </summary>
    public ulong NextTrackId { get; set; } = 2;

    /// <summary>
    /// The id of the last track of the stream
    /// </summary>
    public ulong LastTrackId { get; set; } = 1;

    /// <summary>
    /// The tracks withdrawn from the stream, or before they joined it: their events are let go
    /// </summary>
    public HashSet<ulong> Withdrawn { get; } = [];

    /// <summary>
    /// The output position the player stops at, where the audio of a withdrawn track begins
    /// </summary>
    public ulong? CutAt { get; set; }

    /// <summary>
    /// A track of the stream has started or ended
    /// </summary>
    public bool BoundarySeen { get; set; }

    /// <summary>
    /// The latest track of the stream whose start or end the player has passed
    /// </summary>
    public ulong? ReachedTrackId { get; set; }

    /// <summary>
    /// The last status of the player reported an empty buffer
    /// </summary>
    public bool Dry { get; set; }

    /// <summary>
    /// Output units the player held at its last status
    /// </summary>
    public ulong PlayerBuffered { get; set; }

    /// <summary>
    /// When the stream closes, as a <see cref="System.Diagnostics.Stopwatch"/> timestamp, if no track joins it before
    /// </summary>
    public long? FinishAt { get; set; }

    /// <summary>
    /// The tracks whose source finished before the stream started: the music server ignores <c>STMd</c> before the
    /// first <c>STMs</c>, so theirs wait for that start, or for the end of a track without audio, which never starts
    /// </summary>
    public List<ulong> HeldSourceCompletes { get; } = [];

    /// <summary>
    /// The stream ends after the tracks it has: no track joins it any more
    /// </summary>
    public bool Finishing { get; set; }

    /// <summary>
    /// Track ends that wait for the output to run out before <c>STMu</c>
    /// </summary>
    public List<ulong> PendingTrackEnds { get; } = new List<ulong>(2);

    /// <summary>
    /// A track has joined the stream since the last check of the ends
    /// </summary>
    public bool PendingTrackEndsReady { get; set; }

    /// <summary>
    /// <c>STMu</c> has gone out and no track has started since: as squeezelite-R2 (<c>sentSTMu</c>), the output ends
    /// once
    /// </summary>
    public bool OutputEnded { get; set; }

    /// <summary>
    /// The replacement of the chain
    /// </summary>
    public SwapState Swap { get; set; }

    /// <summary>
    /// The epoch of the swap in flight
    /// </summary>
    public WireU64 SwapEpoch { get; set; }

    /// <summary>
    /// What the stream plays with once the swap in flight happens
    /// </summary>
    public SwappedChain? SwapChain { get; set; }

    /// <summary>
    /// A source of the stream failed: the track fails once the player has played what the stream sent, as
    /// squeezelite-R2 plays its buffer out
    /// </summary>
    public Exception? Failure { get; set; }

    #endregion
}

/// <summary>
/// A track request that waits behind the current track
/// </summary>
internal abstract record NextTrack
{
    #region Constructor

    /// <summary>
    /// Only the nested requests derive from it
    /// </summary>
    private NextTrack()
    {
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// The format is not declared yet
    /// </summary>
    /// <param name="Start">The request</param>
    /// <param name="Metaint">The ICY metadata interval of a release already received</param>
    public sealed record AwaitingFormat(TrackRequest Start, uint? Metaint) : NextTrack;

    /// <summary>
    /// A track for the stream that waits for the source to be released
    /// </summary>
    /// <param name="Request">The request</param>
    public sealed record AwaitingRelease(PendingGroupRequest Request) : NextTrack;

    /// <summary>
    /// The track that starts the next stream, with the source a group preparation already opened for it
    /// </summary>
    /// <param name="Start">The request</param>
    /// <param name="Opened">What the group preparation opened</param>
    public sealed record Ready(TrackRequest Start, OpenedSource? Opened) : NextTrack;

    /// <summary>
    /// A track for the stream being prepared
    /// </summary>
    /// <param name="Preparation">The preparation</param>
    public sealed record PreparingGroup(GroupPreparation Preparation) : NextTrack;

    /// <summary>
    /// A track queued in the stream, until the stream starts feeding it
    /// </summary>
    /// <param name="TrackId">The track</param>
    public sealed record QueuedGroup(ulong TrackId) : NextTrack;

    #endregion
}

/// <summary>
/// The task that prepares the next track of the stream
/// </summary>
internal sealed class GroupPreparation
{
    #region Fields

    /// <summary>
    /// Stops the task
    /// </summary>
    private readonly CancellationTokenSource _cancel;

    /// <summary>
    /// The task
    /// </summary>
    private readonly Task _task;

    #endregion

    #region Constructor

    /// <summary>
    /// The preparation <paramref name="task"/> runs, stopped by <paramref name="cancel"/>
    /// </summary>
    /// <param name="cancel">Stops the task</param>
    /// <param name="task">The task</param>
    public GroupPreparation(CancellationTokenSource cancel, Task task)
    {
        this._cancel = cancel;
        this._task = task;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Waits for the task within the cleanup budget and two seconds; past that it is left to stop on its own
    /// </summary>
    /// <returns>A task that completes once the task has ended or the wait has run out</returns>
    public async Task JoinAsync()
    {
        await this._task.WaitAsync(PipelineProcess.ProcessCleanupBudget + TimeSpan.FromSeconds(2)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (this._task.IsCompleted)
            this._cancel.Dispose();
    }

    /// <summary>
    /// Stops the task and waits for it
    /// </summary>
    /// <returns>A task that completes once the task has ended or the wait has run out</returns>
    public async Task CancelAsync()
    {
        await this._cancel.CancelAsync();
        await this.JoinAsync();
    }

    #endregion
}

/// <summary>
/// What a group preparation opened for a track the stream cannot take. The music server serves a track once: the
/// source is never opened again.
/// </summary>
/// <param name="Connection">The HTTP response, if any, and the byte counter; absent if the connection failed</param>
/// <param name="Input">The source opened and ready to feed; absent when <paramref name="Error"/> fails the track</param>
/// <param name="Error">The track's error, which fails it when it starts</param>
internal sealed record OpenedSource(SourceConnection? Connection, OpenedInput? Input, Exception? Error)
{
    #region Public methods

    /// <summary>
    /// Closes what was opened
    /// </summary>
    /// <returns>A task that completes once the input is closed</returns>
    public async Task ShutdownAsync()
    {
        if (this.Input is OpenedInput input)
            await input.Track.ShutdownAsync();
    }

    #endregion
}

/// <summary>
/// The connected source of a track
/// </summary>
/// <param name="Response">The raw HTTP response head, for the music server; <see langword="null"/> for a pushed track</param>
/// <param name="Counter">The byte counter of the source</param>
internal sealed record SourceConnection(byte[]? Response, TransportCounter Counter);

/// <summary>
/// A source opened and ready to feed, with what the signal path shows of it
/// </summary>
/// <param name="Track">The track</param>
/// <param name="Source">The source the conversion sees</param>
/// <param name="Label">The container, for the signal path</param>
/// <param name="Reading">How the server reads the source</param>
/// <param name="MetadataStream">The stream the metadata task sends the source's metadata to</param>
internal sealed record OpenedInput(PreparedTrack Track, Source Source, string Label, Reading Reading, Watch<WireU64> MetadataStream);

/// <summary>
/// A track request that may join the playing stream
/// </summary>
/// <param name="Start">The request</param>
/// <param name="Stream">The stream</param>
/// <param name="TrackId">The id the track takes in the stream</param>
/// <param name="Expected">What the track must share with the stream to join it</param>
internal sealed record PendingGroupRequest(TrackRequest Start, WireU64 Stream, ulong TrackId, Compatibility Expected);

/// <summary>
/// Events of the task of a stream, tagged with the stream they belong to
/// </summary>
/// <param name="Stream">The stream</param>
internal abstract record TrackEvent(WireU64 Stream)
{
    #region Public methods

    /// <summary>
    /// Lets go what the event carries when the actor does not take it
    /// </summary>
    /// <returns>A task that completes once what the event carries is let go</returns>
    public virtual Task DiscardAsync() => Task.CompletedTask;

    #endregion

    #region Nested classes

    /// <summary>
    /// The source of a track is connected
    /// </summary>
    /// <param name="Stream">The stream</param>
    /// <param name="TrackId">The track</param>
    /// <param name="Response">The raw HTTP response head; <see langword="null"/> for a pushed track</param>
    /// <param name="SourceBytes">The byte counter of the source</param>
    public sealed record Connected(WireU64 Stream, ulong TrackId, byte[]? Response, TransportCounter SourceBytes) : TrackEvent(Stream);

    /// <summary>
    /// In-band metadata of a source
    /// </summary>
    /// <param name="Stream">The stream</param>
    /// <param name="Bytes">The metadata block</param>
    public sealed record Metadata(WireU64 Stream, byte[] Bytes) : TrackEvent(Stream);

    /// <summary>
    /// The stream has started
    /// </summary>
    /// <param name="Stream">The stream</param>
    /// <param name="State">The actor's side of the stream</param>
    public sealed record StreamReady(WireU64 Stream, StreamState State) : TrackEvent(Stream)
    {
        #region Public methods

        /// <inheritdoc/>
        public override Task DiscardAsync()
        {
            this.State.Handle.Close();
            return Task.CompletedTask;
        }

        #endregion
    }

    /// <summary>
    /// The player holds enough audio to start
    /// </summary>
    /// <param name="Stream">The stream</param>
    public sealed record Buffered(WireU64 Stream) : TrackEvent(Stream);

    /// <summary>
    /// The player has prepared <paramref name="Epoch"/>
    /// </summary>
    /// <param name="Stream">The stream</param>
    /// <param name="Epoch">The epoch prepared</param>
    /// <param name="Format">The format the player receives</param>
    /// <param name="Command">The command line of the epoch's chain; <see langword="null"/> for native DSD</param>
    /// <param name="Acknowledged">Completed once the actor has taken the epoch</param>
    public sealed record Prepared(WireU64 Stream, WireU64 Epoch, AudioFormat Format, IReadOnlyList<string>? Command, TaskCompletionSource Acknowledged) : TrackEvent(Stream)
    {
        #region Public methods

        /// <inheritdoc/>
        public override Task DiscardAsync()
        {
            this.Acknowledged.TrySetCanceled();
            return Task.CompletedTask;
        }

        #endregion
    }

    /// <summary>
    /// The stream is about to leave its epoch for <paramref name="Epoch"/>
    /// </summary>
    /// <param name="Stream">The stream</param>
    /// <param name="Epoch">The epoch of the swap</param>
    /// <param name="Acknowledged">Completed once the actor has taken the swap</param>
    public sealed record Swapping(WireU64 Stream, WireU64 Epoch, TaskCompletionSource Acknowledged) : TrackEvent(Stream)
    {
        #region Public methods

        /// <inheritdoc/>
        public override Task DiscardAsync()
        {
            this.Acknowledged.TrySetCanceled();
            return Task.CompletedTask;
        }

        #endregion
    }

    /// <summary>
    /// The swap to <paramref name="Epoch"/> did not happen
    /// </summary>
    /// <param name="Stream">The stream</param>
    /// <param name="Epoch">The epoch of the swap</param>
    public sealed record SwapRefused(WireU64 Stream, WireU64 Epoch) : TrackEvent(Stream);

    /// <summary>
    /// A track source of the stream has been read to its end
    /// </summary>
    /// <param name="Stream">The stream</param>
    /// <param name="TrackId">The track</param>
    /// <param name="SourceBytes">The bytes read from the source</param>
    public sealed record GroupSourceComplete(WireU64 Stream, ulong TrackId, ulong SourceBytes) : TrackEvent(Stream);

    /// <summary>
    /// The next track of the stream is ready to join it
    /// </summary>
    /// <param name="Stream">The stream</param>
    /// <param name="Compatibility">What the track shares with the stream</param>
    /// <param name="Track">The track</param>
    /// <param name="Source">The source steps of the track, for the signal path</param>
    /// <param name="Autoplay">The source asks to start as soon as the player is ready</param>
    public sealed record NextGroupPrepared(WireU64 Stream, Compatibility Compatibility, PreparedTrack Track, List<SignalStep> Source, bool Autoplay)
        : TrackEvent(Stream)
    {
        #region Public methods

        /// <inheritdoc/>
        public override Task DiscardAsync() => this.Track.ShutdownAsync();

        #endregion
    }

    /// <summary>
    /// The next track has become the one being fed
    /// </summary>
    /// <param name="Stream">The stream</param>
    /// <param name="TrackId">The track</param>
    public sealed record GroupPromoted(WireU64 Stream, ulong TrackId) : TrackEvent(Stream);

    /// <summary>
    /// A track the stream cannot take starts its own stream with what was opened for it
    /// </summary>
    /// <param name="Stream">The stream</param>
    /// <param name="TrackId">The id the track would have had in the stream</param>
    /// <param name="Start">The request of the track</param>
    /// <param name="Opened">What was opened for it</param>
    public sealed record GroupBreak(WireU64 Stream, ulong TrackId, TrackRequest Start, OpenedSource Opened)
        : TrackEvent(Stream)
    {
        #region Public methods

        /// <inheritdoc/>
        public override Task DiscardAsync() => this.Opened.ShutdownAsync();

        #endregion
    }

    /// <summary>
    /// The stream has sent all its output
    /// </summary>
    /// <param name="Stream">The stream</param>
    /// <param name="Outcome">How the stream ended</param>
    public sealed record ProductionComplete(WireU64 Stream, StreamOutcome Outcome) : TrackEvent(Stream);

    /// <summary>
    /// The track failed
    /// </summary>
    /// <param name="Stream">The stream</param>
    /// <param name="Message">Why</param>
    /// <param name="Issues">Why the conversion refused the track, shown on the player card</param>
    public sealed record Failed(WireU64 Stream, string Message, List<Issue> Issues) : TrackEvent(Stream);

    #endregion
}

/// <summary>
/// A player position whose track boundaries are still to report
/// </summary>
/// <param name="Epoch">The epoch</param>
/// <param name="Position">The furthest position observed</param>
/// <param name="State">The state observed; ended once observed ended</param>
internal readonly record struct PendingGroupObservation(WireU64 Epoch, ulong Position, PlaybackState State)
{
    #region Public methods

    /// <summary>
    /// Merges an observation into the pending one of the same epoch, keeping the furthest position and the ended
    /// state
    /// </summary>
    /// <param name="pending">The pending observation, if any</param>
    /// <param name="epoch">The epoch observed</param>
    /// <param name="position">The position observed</param>
    /// <param name="state">The state observed</param>
    /// <returns>The merged observation</returns>
    public static PendingGroupObservation Merge(PendingGroupObservation? pending, WireU64 epoch, ulong position, PlaybackState state)
    {
        if (pending is PendingGroupObservation current && current.Epoch == epoch)
        {
            return current with
            {
                Position = Math.Max(current.Position, position),
                State = state == PlaybackState.Ended || current.State != PlaybackState.Ended ? state : current.State,
            };
        }

        return new PendingGroupObservation(epoch, position, state);
    }

    #endregion
}

/// <summary>
/// A session report waiting to be sent
/// </summary>
/// <param name="Stream">The stream the report belongs to; the connection report can come before the epoch is prepared</param>
/// <param name="Event">What happened</param>
/// <param name="Report">The playback state</param>
internal readonly record struct PendingStat(WireU64? Stream, SessionEvent Event, PlaybackReport Report);

/// <summary>
/// The bounded backlog of session reports
/// </summary>
internal sealed class PendingStats
{
    #region Constants

    /// <summary>
    /// Session reports waiting to be sent, deferred track ends included
    /// </summary>
    public const int Capacity = 256;

    #endregion

    #region Public methods

    /// <summary>
    /// Drops every report and every held place
    /// </summary>
    public void Clear()
    {
        this.Queue.Clear();
        this.DeferredTerminals = 0;
    }

    /// <summary>
    /// Queues a report
    /// </summary>
    /// <param name="stream">The stream the report belongs to</param>
    /// <param name="sessionEvent">What happened</param>
    /// <param name="report">The playback state</param>
    /// <exception cref="InvalidOperationException">The backlog is full</exception>
    public void Push(WireU64? stream, SessionEvent sessionEvent, PlaybackReport report)
    {
        this.EnsureCapacity();
        this.Queue.Enqueue(new PendingStat(stream, sessionEvent, report));
    }

    /// <summary>
    /// Holds a place for a track end announced later
    /// </summary>
    /// <exception cref="InvalidOperationException">The backlog is full</exception>
    public void ReserveTerminal()
    {
        this.EnsureCapacity();
        this.DeferredTerminals++;
    }

    /// <summary>
    /// Turns a held place into the track end report
    /// </summary>
    /// <param name="stream">The stream the report belongs to</param>
    /// <param name="track">The request of the track that ended</param>
    /// <param name="report">The playback state</param>
    /// <exception cref="InvalidOperationException">No place is held, or the backlog is full</exception>
    public void ReleaseTerminal(WireU64 stream, TrackRequest track, PlaybackReport report)
    {
        if (this.DeferredTerminals == 0)
            throw new InvalidOperationException("group terminal reservation missing");

        this.DeferredTerminals--;
        this.Push(stream, new SessionEvent(SessionEventKind.TrackEnded, track), report);
    }

    /// <summary>
    /// Gives back the places held for <paramref name="count"/> track ends that will not be announced
    /// </summary>
    /// <param name="count">The track ends</param>
    /// <exception cref="InvalidOperationException">Fewer places are held</exception>
    public void CancelTerminals(int count)
    {
        if (this.DeferredTerminals < count)
            throw new InvalidOperationException("group terminal reservation mismatch");

        this.DeferredTerminals -= count;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Fails when the backlog is full: a report is never lost or reordered
    /// </summary>
    private void EnsureCapacity()
    {
        if (this.Count >= Capacity)
            throw new InvalidOperationException($"session report backlog reached bounded capacity ({Capacity}); refusing to lose or reorder a notification");
    }

    #endregion

    #region Properties

    /// <summary>
    /// The reports ready to send
    /// </summary>
    public Queue<PendingStat> Queue { get; } = new Queue<PendingStat>(Capacity);

    /// <summary>
    /// Places held for track ends that wait for the output to run out
    /// </summary>
    public int DeferredTerminals { get; private set; }

    /// <summary>
    /// The places taken
    /// </summary>
    public int Count => this.Queue.Count + this.DeferredTerminals;

    /// <summary>
    /// No place is taken
    /// </summary>
    public bool IsEmpty => this.Count == 0;

    /// <summary>
    /// The free places
    /// </summary>
    public int Available => Capacity - this.Count;

    #endregion
}
