// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Players;
using LuxDsp.Engine.Sources;
using LuxDsp.Sources;
using LuxHPA.Protocol;
using LuxHPA.Protocol.Messages;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading.Channels;

namespace LuxDsp.Engine.Playback;

/// <summary>
/// The state of a source session while its player is connected
/// </summary>
internal sealed class Connection
{
    #region Constants

    /// <summary>
    /// Capacity of the channel of track task events
    /// </summary>
    private const int TrackEvents = 32;

    #endregion

    #region Static fields

    /// <summary>
    /// What is left to play when a stream that has reached its last track closes, on top of the time its chain takes
    /// to process what it holds: the time to deliver the first of that end to the player
    /// </summary>
    private static readonly TimeSpan s_finishMargin = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// The tick of the player's clock, which a position estimated from two of its readings can be ahead by: an epoch
    /// stopped at a position waits it out, so that the track being heard keeps its last samples
    /// </summary>
    private static readonly TimeSpan s_clockTick = TimeSpan.FromMilliseconds(1);

    /// <summary>
    /// The longest wait for the receipt of the terminal epoch once the session has ended
    /// </summary>
    private static readonly TimeSpan s_terminalReceipt = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The issues of a status that has none; shared, and never changed
    /// </summary>
    private static readonly List<Issue> s_noIssues = new List<Issue>();

    #endregion

    #region Fields

    /// <summary>
    /// The actor of the player the session serves
    /// </summary>
    private readonly PlayerActor _actor;

    /// <summary>
    /// Ends the actor
    /// </summary>
    private readonly CancellationToken _cancel;

    /// <summary>
    /// The commands of the source
    /// </summary>
    private readonly ICommandSource _reader;

    /// <summary>
    /// The reports to the source
    /// </summary>
    private readonly IReportSink _writer;

    /// <summary>
    /// The volume of the music server in this session: whether the device volume goes back to it, and the echoes of
    /// what went back
    /// </summary>
    private readonly MusicServerVolume _musicServerVolume;

    /// <summary>
    /// The events of the track tasks
    /// </summary>
    private readonly Channel<TrackEvent> _tracks = Channel.CreateBounded<TrackEvent>(TrackEvents);

    /// <summary>
    /// The finite controls sent to the player whose result is awaited, by command id
    /// </summary>
    private readonly Dictionary<ulong, FiniteControl> _finiteControls = new Dictionary<ulong, FiniteControl>();

    /// <summary>
    /// The reports queued for the source and the room held for the deferred track ends
    /// </summary>
    private readonly PendingStats _pendingNotifications = new PendingStats();

    /// <summary>
    /// The track that owns the player
    /// </summary>
    private CurrentTrack? _current;

    /// <summary>
    /// The track that waits to follow the current one
    /// </summary>
    private NextTrack? _next;

    /// <summary>
    /// The last epoch whose <c>Prepared</c> was taken from the messages of the player: those it sent before are applied
    /// </summary>
    private WireU64? _playerPrepared;

    /// <summary>
    /// The epoch whose <c>Stop</c> or <c>Flush</c> receipt the player still owes
    /// </summary>
    private WireU64? _pendingTerminal;

    /// <summary>
    /// The player shows as idle once the receipt of the pending terminal arrives
    /// </summary>
    private bool _idleOnTerminal;

    /// <summary>
    /// The figures the reports to the source carry
    /// </summary>
    private PlaybackReport _report;

    /// <summary>
    /// The last position the player observed, from which the track time is estimated
    /// </summary>
    private Live? _live;

    /// <summary>
    /// Units per second of the output of the prepared epoch
    /// </summary>
    private uint? _outputRate;

    /// <summary>
    /// The last track time reported to the source, in milliseconds
    /// </summary>
    private uint _lastElapsed;

    /// <summary>
    /// The state of the playing epoch as the player last reported it
    /// </summary>
    private PlaybackState? _playbackState;

    /// <summary>
    /// The gains of the last volume of the source taken
    /// </summary>
    private Gains? _volume;

    /// <summary>
    /// The volume of the source on its curve that goes with <see cref="_volume"/>, the neutral volume of the player
    /// </summary>
    private int _sourceVolume;

    /// <summary>
    /// The last volume of the source holds the output level fixed
    /// </summary>
    private bool _sourceFixed;

    /// <summary>
    /// The last volume of the source is the one it took for the neutral volume the player reported, whose level the
    /// player keeps
    /// </summary>
    private bool _volumeReported;

    /// <summary>
    /// The gains of the source for the neutral volume the player last reported from its device, until the source holds
    /// them: no higher gain reaches the player meanwhile
    /// </summary>
    private Gains? _deviceVolume;

    /// <summary>
    /// The device volume is still to be told to the source
    /// </summary>
    private bool _deviceVolumeUnreported;

    /// <summary>
    /// The neutral volume the player reported for the device volume in this connection. One kept from an earlier
    /// connection has none, and may be above the level the device holds now: it caps the volumes of the source, and
    /// neither the source nor the player takes it.
    /// </summary>
    private int? _deviceLevel;

    /// <summary>
    /// The gains of the last volume of the source above the device volume
    /// </summary>
    private Gains? _blockedVolume;

    /// <summary>
    /// The device volume is the volume 0 of an output where no level of the music server was set
    /// </summary>
    private bool _newOutput;

    /// <summary>
    /// The adjustable levels of the music server in this session
    /// </summary>
    private readonly SettledLevels _levels = new SettledLevels();

    /// <summary>
    /// The observation of the player still to be turned into group boundary notifications
    /// </summary>
    private PendingGroupObservation? _pendingObservation;

    /// <summary>
    /// The observed end of the epoch, still to be settled once its boundaries are queued
    /// </summary>
    private PendingGroupObservation? _pendingGroupTerminal;

    /// <summary>
    /// The epoch to stop once its notifications are out
    /// </summary>
    private WireU64? _pendingStop;

    #endregion

    #region Properties

    /// <summary>
    /// The source has sent a command, so it knows the player
    /// </summary>
    public bool SourceHeard { get; private set; }

    #endregion

    #region Constructor

    /// <summary>
    /// The session <paramref name="session"/> of the player of <paramref name="actor"/>, with the volume of the music
    /// server <paramref name="musicServerVolume"/>, served until <paramref name="cancel"/>
    /// </summary>
    /// <param name="actor">The actor of the player</param>
    /// <param name="session">The session with the source</param>
    /// <param name="musicServerVolume">The volume of the music server in this session</param>
    /// <param name="cancel">Ends the actor</param>
    public Connection(PlayerActor actor, Session session, MusicServerVolume musicServerVolume, CancellationToken cancel)
    {
        this._actor = actor;
        this._cancel = cancel;
        this._reader = session.Commands;
        this._writer = session.Reports;
        this._musicServerVolume = musicServerVolume;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Serves the session until it ends or fails, then ends what plays on the player
    /// </summary>
    /// <returns>A task that fails once the session has ended</returns>
    /// <exception cref="InvalidOperationException">The session ended: always, with the reason</exception>
    public async Task RunAsync()
    {
        ActivePlayer active = this._actor.Active;
        PlayerRegistry registry = this._actor.Registry;
        // Wakes the loop: a message of the player or the end of any other wait
        Notify wake = new Notify();
        PlayerFeed playerEvents = active.Handle.Feed(wake, out PendingVolume? pendingVolume);
        ulong lifecycleSeen = registry.Lifecycle.Current.Version;
        (string? failure, ulong failureSeen) = this._writer.Failure.Current;
        if (failure is not null)
            throw new InvalidOperationException($"source session failed: {failure}");

        (string? volumeError, ulong volumeSeen) = this._musicServerVolume.Failure.Current;
        registry.SetVolumeError(active.Id, active.Generation, volumeError);
        this._deviceLevel = pendingVolume?.NeutralVolume;
        this._deviceVolumeUnreported = this._deviceLevel is not null;
        if (pendingVolume is PendingVolume pending)
            this._deviceVolume = new Gains(pending.Left, pending.Right);
        if (this._actor.Output.Untouched && this._deviceVolume is Gains found)
        {
            this._deviceVolume = null;
            this._deviceVolumeUnreported = false;
            await registry.ClearDeviceVolumeAsync(active, found.Left, found.Right);
        }

        using SessionWaits waits = new SessionWaits(this._cancel, wake.NotifyWaiters, failureSeen, volumeSeen, lifecycleSeen);
        Exception ended;
        try
        {
            while (true)
            {
                await this.FollowOutputAsync(this._sourceFixed);
                this.TakeChosenLevel();
                this.ReportDeviceVolume();
                await this.AdvanceAsync();
                WireU64? streamId = this._current?.StreamId;
                long? finishAt = this._current?.FinishAt;
                InputGates gates = this.OpenGates();
                this.ArmWaits(waits, gates, finishAt);
                await this.TakeInputAsync(waits, gates, streamId, playerEvents, wake);
            }
        }
        catch (Exception error)
        {
            ended = error;
        }

        // The waits end before the cleanup reads the player's messages
        await waits.EndAsync();

        NextTrack? waiting = this._next;
        this._next = null;
        await CancelNextAsync(waiting);
        Exception? cleanup = null;
        try
        {
            await this.CleanupAsync(playerEvents);
        }
        catch (Exception error)
        {
            cleanup = error;
        }

        // What the tasks sent and nobody took is let go
        this._tracks.Writer.TryComplete();
        while (this._tracks.Reader.TryRead(out TrackEvent? left))
            await left.DiscardAsync();
        if (cleanup is not null)
        {
            active.Handle.Disconnect();
            throw new InvalidOperationException($"fail-closed source session cleanup: {cleanup.Message}", cleanup);
        }

        ExceptionDispatchInfo.Throw(ended);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Follows the output of the player: on one where no level of the music server was set the volume is 0 at once, a
    /// device volume no level of the music server exceeds until it holds it
    /// </summary>
    /// <param name="fixedLevel">The source holds the output level fixed, which plays at unity on any output</param>
    /// <returns>A task that completes once the volume is 0 on a new output</returns>
    /// <exception cref="InvalidOperationException">The player refused the volume</exception>
    private async Task FollowOutputAsync(bool fixedLevel)
    {
        ActivePlayer active = this._actor.Active;
        OutputLevel level = this._actor.Output;
        if (this._actor.Registry.OutputOf(active.Id, active.Generation) is not DeviceRef output)
            return;

        level.Follow(output);
        if (level.Held || this._newOutput || fixedLevel)
            return;

        PlaybackLog.NewOutput(this._actor.Logger, output.Backend.Kind, output.Id);
        Gains? earlier = this._deviceVolume;
        SourceVolume lowest = this._musicServerVolume.Lowest;
        Gains silent = new Gains(lowest.GainQ16_16, lowest.GainQ16_16);
        this._newOutput = true;
        this._deviceVolume = silent;
        this._deviceLevel = lowest.NeutralVolume;
        this._deviceVolumeUnreported = true;
        this._blockedVolume = null;
        this._levels.Restart();
        this.TakeVolume(silent, lowest.NeutralVolume, false, false);
        if (earlier is Gains device)
            await this._actor.Registry.ClearDeviceVolumeAsync(active, device.Left, device.Right);
    }

    /// <summary>
    /// Ends the volume 0 of a new output on the level a music server that cannot be told a volume was set to since
    /// </summary>
    /// <exception cref="InvalidOperationException">The player refused the volume</exception>
    private void TakeChosenLevel()
    {
        if (!this._newOutput || this._musicServerVolume.TellsNewOutput || this._levels.Chosen() is not SessionCommand.Volume chosen)
            return;

        this._newOutput = false;
        this._actor.Output.Held = true;
        this._deviceVolume = null;
        this._deviceVolumeUnreported = false;
        this.TakeVolume(new Gains((int)chosen.Left, (int)chosen.Right), chosen.NeutralVolume, false, false);
    }

    /// <summary>
    /// Tells the source the volume set on the device of the player, or the volume 0 of a new output, once the source
    /// has sent a command
    /// </summary>
    private void ReportDeviceVolume()
    {
        if (!this.SourceHeard || !this._deviceVolumeUnreported)
            return;

        // A music server that holds the output level fixed has no volume to take: its first adjustable level tells. One
        // the player is not connected to yet is told in a later turn.
        if (this._newOutput)
        {
            this._deviceVolumeUnreported = !this._levels.Heard || !this._musicServerVolume.Reset();
            return;
        }

        this._deviceVolumeUnreported = false;
        if (this._deviceVolume is not null && this._deviceLevel is int level && this._musicServerVolume.Send(level) is SourceVolume adopted)
        {
            PlaybackLog.DeviceVolumeSent(this._actor.Logger, adopted.NeutralVolume, adopted.GainQ16_16);
            // Also in the playing track: a resumed player gets its last volume again, which must be the level it holds
            this.TakeVolume(new Gains(adopted.GainQ16_16, adopted.GainQ16_16), adopted.NeutralVolume, false, true);
        }
    }

    /// <summary>
    /// The inputs the loop may take in this turn, given the room left in the reports and what is pending
    /// </summary>
    /// <returns>The inputs open in this turn</returns>
    private InputGates OpenGates()
    {
        bool noObservation = this._pendingObservation is null;
        bool noNotification = this._pendingNotifications.IsEmpty;
        return new InputGates(
            // Track events may queue two reports, player events one
            Track: this._pendingNotifications.Available >= 2,
            Player: this._pendingNotifications.Available >= 1,
            Reserve: this._pendingNotifications.Queue.Count > 0,
            Observe: this._pendingStop is null && !noObservation && noNotification,
            Settle: this._pendingGroupTerminal is not null && noObservation && noNotification,
            Stop: this._pendingStop is not null && noNotification && noObservation,
            Tick: this._playbackState == PlaybackState.Playing
                && this._pendingNotifications.Queue.Count == 0
                && this._pendingNotifications.Available > 0);
    }

    /// <summary>
    /// Arms the waits of the inputs open in this turn that are not armed yet
    /// </summary>
    /// <param name="waits">The waits of the session</param>
    /// <param name="gates">The inputs open in this turn</param>
    /// <param name="finishAt">When the stream closes, if it is scheduled</param>
    private void ArmWaits(SessionWaits waits, InputGates gates, long? finishAt)
    {
        // Every wait armed wakes the loop when it ends; the player's messages wake it through the feed
        waits.Command ??= waits.Arm(this._reader.NextAsync(waits.Token).AsTask());
        if (gates.Track)
            waits.Track ??= waits.Arm(this._tracks.Reader.WaitToReadAsync(waits.Token).AsTask());
        if (gates.Reserve)
            waits.Reserve ??= waits.Arm(this._writer.ReserveAsync(waits.Token).AsTask());
        waits.FailureChanged ??= waits.Arm(this._writer.Failure.ChangedSince(waits.FailureSeen));
        waits.VolumeChanged ??= waits.Arm(this._musicServerVolume.Failure.ChangedSince(waits.VolumeSeen));
        waits.LifecycleChanged ??= waits.Arm(this._actor.Registry.Lifecycle.ChangedSince(waits.LifecycleSeen));
        if (finishAt is long at)
            waits.ArmFinish(at);
        if (gates.Tick)
            waits.ArmTick();
    }

    /// <summary>
    /// Takes one input, waiting until one is ready: the first ready in order of priority. The reports go out before
    /// new inputs are taken, which the backlog limits anyway.
    /// </summary>
    /// <param name="waits">The waits of the session</param>
    /// <param name="gates">The inputs open in this turn</param>
    /// <param name="streamId">The stream of the current track, if any</param>
    /// <param name="playerEvents">The messages of the player</param>
    /// <param name="wake">Wakes the loop when a wait ends or the player sends a message</param>
    /// <returns>A task that completes once an input is taken</returns>
    /// <exception cref="InvalidOperationException">The session ended</exception>
    private async Task TakeInputAsync(SessionWaits waits, InputGates gates, WireU64? streamId, PlayerFeed playerEvents, Notify wake)
    {
        ActivePlayer active = this._actor.Active;
        PlayerRegistry registry = this._actor.Registry;
        while (true)
        {
            // Taken before the inputs are looked at: an input ready from here on ends the wait below at once
            ulong seen = wake.Version;
            if (this._cancel.IsCancellationRequested)
                throw new InvalidOperationException("player actor cancelled");

            if (waits.FailureChanged is not null && waits.FailureChanged.IsCompleted)
            {
                waits.FailureChanged = null;
                (string? failure, ulong failureSeen) = this._writer.Failure.Current;
                waits.FailureSeen = failureSeen;
                if (failure is not null)
                    throw new InvalidOperationException($"source session failed: {failure}");

                return;
            }

            if (waits.VolumeChanged is not null && waits.VolumeChanged.IsCompleted)
            {
                waits.VolumeChanged = null;
                (string? volumeError, ulong volumeSeen) = this._musicServerVolume.Failure.Current;
                waits.VolumeSeen = volumeSeen;
                registry.SetVolumeError(active.Id, active.Generation, volumeError);
                return;
            }

            if (waits.LifecycleChanged is not null && waits.LifecycleChanged.IsCompleted)
            {
                waits.LifecycleChanged = null;
                waits.LifecycleSeen = registry.Lifecycle.Current.Version;
                if (this._current is CurrentTrack swapped && swapped.Swap == SwapState.None)
                    swapped.Swap = SwapState.Wanted;
                return;
            }

            if (waits.TakeFiredFinish() is long fired)
            {
                // An end that moved later is armed again; one that is not scheduled any more is ignored
                if (this._current is CurrentTrack finishing && finishing.FinishAt is long due && due <= fired)
                {
                    finishing.FinishAt = null;
                    if (this._pendingStop is not null)
                        return;
                    if (finishing.CutAt is ulong cut)
                    {
                        this.EndAtCut(finishing, cut);
                    }
                    else if (finishing.PendingSources.Count == 0 && this._next is null)
                    {
                        finishing.FinishStream();
                    }
                }
                return;
            }

            if (gates.Reserve && waits.Reserve is not null && waits.Reserve.IsCompleted)
            {
                Task reserved = waits.Reserve;
                waits.Reserve = null;
                await reserved;
                // A report of an obsolete stream leaves the room reserved for the next one
                if (!this.SendNotification(streamId))
                    waits.Reserve = Task.CompletedTask;
                return;
            }

            if (gates.Observe && this._pendingObservation is PendingGroupObservation observation)
            {
                this.ObserveGroup(observation);
                return;
            }

            if (gates.Settle && this._pendingGroupTerminal is PendingGroupObservation groupTerminal)
            {
                this.SettleGroupTerminal(groupTerminal, streamId);
                return;
            }

            if (gates.Stop && this._pendingStop is WireU64 fence)
            {
                await this.StopAtFenceAsync(fence);
                return;
            }

            if (waits.Command is not null && waits.Command.IsCompleted)
            {
                Task<SessionCommand?> received = waits.Command;
                waits.Command = null;
                SessionCommand command = await received ?? throw new InvalidOperationException("source closed the session");
                this.SourceHeard = true;
                await this.OnCommandAsync(command, streamId);
                return;
            }

            // The volume of an epoch follows the levels the player sent before it prepared the epoch
            if (gates.Track
                && this._tracks.Reader.TryPeek(out TrackEvent? first)
                && first is TrackEvent.Prepared prepared
                && prepared.Epoch != this._playerPrepared
                && await this.TakePlayerMessageAsync(playerEvents, streamId))
                return;

            if (gates.Track && waits.Track is not null && waits.Track.IsCompleted)
            {
                Task<bool> ready = waits.Track;
                waits.Track = null;
                if (!await ready)
                    throw new InvalidOperationException("track event channel closed");

                if (this._tracks.Reader.TryRead(out TrackEvent? trackEvent))
                    await this.OnTrackEventAsync(trackEvent, streamId);
                return;
            }

            if (gates.Player && await this.TakePlayerMessageAsync(playerEvents, streamId))
                return;

            if (gates.Tick && waits.TakeFiredTick())
            {
                this._pendingNotifications.Push(
                    streamId, new SessionEvent(SessionEventKind.Status, this._current?.ReachedRequest), this._report);
                return;
            }

            // The end of the actor ends the wait, and the check above then stops the loop
            await wake.WaitAsync(seen, waits.Token);
        }
    }

    /// <summary>
    /// Starts a ready track, swaps the chain while nothing else is pending and releases the group terminals that
    /// became eligible
    /// </summary>
    /// <returns>A task that completes once the state has advanced</returns>
    private async Task AdvanceAsync()
    {
        if (this._current is null && this._pendingTerminal is null && this._next is NextTrack.Ready ready)
        {
            this._next = null;
            this._playbackState = null;
            WireU64 epoch;
            try
            {
                epoch = this._actor.AllocateEpoch();
            }
            catch (InvalidOperationException)
            {
                if (ready.Opened is OpenedSource opened)
                    await opened.ShutdownAsync();
                throw;
            }
            this._current = await TrackTask.SpawnAsync(ready.Start, ready.Opened, this._actor, epoch, this._tracks.Writer, this._cancel);
        }

        // A refused swap reports the failure: it waits for room in the reports
        if (this._pendingStop is null && this._pendingTerminal is null && this._next is null && this._pendingNotifications.Available >= 1)
            await this.SwapChainAsync();

        // Deferred terminals already own capacity; becoming eligible cannot overflow
        if (this._current is CurrentTrack track && track.Stream is not null)
        {
            if (this._playbackState == PlaybackState.Ended)
            {
                foreach (ulong trackId in track.PendingTrackEnds)
                {
                    PlaybackLog.TerminalQueued(this._actor.Logger, trackId);
                    this._pendingNotifications.ReleaseTerminal(
                        track.StreamId, track.Requests[trackId], this._report with { Epoch = track.Epoch });
                    track.OutputEnded = true;
                }
                track.PendingTrackEnds.Clear();
            }
            else if (track.PendingTrackEndsReady)
            {
                // A track has joined the stream before the output ran out: the output goes on, and nothing has ended
                this._pendingNotifications.CancelTerminals(track.PendingTrackEnds.Count);
                track.PendingTrackEnds.Clear();
            }
            track.PendingTrackEndsReady = false;
        }
    }

    /// <summary>
    /// Replaces the chain of the playing stream when the player settings give a different one. Settings that give no
    /// chain for the stream refuse the playing track, as they would refuse the next one.
    /// </summary>
    /// <returns>A task that completes once the swap is requested or not needed</returns>
    private async Task SwapChainAsync()
    {
        if (this._current is not CurrentTrack track || track.Swap != SwapState.Wanted || !track.Prepared || track.Failed)
            return;

        track.Swap = SwapState.None;
        if (track.Stream is not StreamState state)
            return;

        ActivePlayer active = this._actor.Active;
        TrackSetup? setup = this._actor.Registry.TrackSetup(active.Id, active.Generation);
        if (setup is null || setup == track.Setup)
            return;

        PlannedStream planned;
        try
        {
            planned = await TrackTask.PlanStreamAsync(this._actor, setup, state.Source, state.Compatibility.Front, track.Cancel.Token);
        }
        catch (Exception error)
        {
            PlaybackLog.NoChainForSettings(this._actor.Logger, error.Message);
            this.StopOnFailure(track, track.StreamId, TrackFailure.PipelineFailed, ConversionRefusal.IssuesOf(error));
            return;
        }

        Compatibility compatibility = Compatibility.Of(setup.Profile, planned.Plan);
        Signal signal = Signal.Of(state.Signal.Source, planned.Plan, this._actor.Engine.Settings.Backend, setup.Conversion.BitPerfect);
        signal.Joined = new List<JoinedSource>(state.Signal.Joined);
        if (compatibility == state.Compatibility)
        {
            // The same chain goes on in the same epoch
            signal.Command = state.Signal.Command;
            this._actor.Registry.SetSignalPath(
                active.Id,
                active.Generation,
                setup.Profile,
                signal.Presence(track.Epoch, planned.Plan.Output, state.Handle.Meters));
            planned.Leases?.Dispose();
            state.Signal = signal;
            track.Setup = setup;
            return;
        }

        WireU64 swapEpoch;
        try
        {
            swapEpoch = this._actor.AllocateEpoch();
        }
        catch (InvalidOperationException)
        {
            planned.Leases?.Dispose();
            throw;
        }

        state.Leases.Queue(swapEpoch, planned.Leases);
        try
        {
            state.Handle.Swap(swapEpoch, planned.Plan);
        }
        catch (InvalidOperationException)
        {
            state.Leases.Drop(swapEpoch);
            throw;
        }

        track.Swap = SwapState.InFlight;
        track.SwapEpoch = swapEpoch;
        track.SwapChain = new SwappedChain(compatibility, signal, setup);
    }

    /// <summary>
    /// Applies a command of the source
    /// </summary>
    /// <param name="command">The command</param>
    /// <param name="streamId">The stream of the current track, if any</param>
    /// <returns>A task that completes once the command is applied</returns>
    private async Task OnCommandAsync(SessionCommand command, WireU64? streamId)
    {
        PlayerHandle player = this._actor.Active.Handle;
        ILogger logger = this._actor.Logger;
        switch (command)
        {
            case SessionCommand.Start start:
                await this.OnStartAsync(start.Track);
                return;
            case SessionCommand.Release release:
                this.OnRelease(release.MetadataInterval);
                return;
            case SessionCommand.Pause pause:
                PlaybackLog.PauseRequested(logger, pause.Milliseconds);
                this._current?.Transport(new Transport(TransportKind.Pause, pause.Milliseconds), player, this._finiteControls);
                return;
            case SessionCommand.Skip skip:
                PlaybackLog.SkipRequested(logger, skip.Milliseconds);
                this._current?.Transport(new Transport(TransportKind.Skip, skip.Milliseconds), player, this._finiteControls);
                return;
            case SessionCommand.Resume resume:
                PlaybackLog.ResumeRequested(logger, resume.At);
                this._current?.Transport(new Transport(TransportKind.Resume, resume.At), player, this._finiteControls);
                return;
            case SessionCommand.Status status:
                this._pendingNotifications.Push(
                    streamId, new SessionEvent(SessionEventKind.Status, this._current?.ReachedRequest, status.Echo),
                    this._report);
                return;
            case SessionCommand.Volume volume:
                await this.OnVolumeAsync(volume);
                return;
            case SessionCommand.Format declared:
                await this.OnFormatAsync(declared.Declared);
                return;
            default:
                bool flush = command == SessionCommand.Flush;
                PlaybackLog.TerminateRequested(logger, flush ? "flush" : "stop");
                if (flush && this._current?.BoundarySeen != false)
                {
                    await this.WithdrawNextAsync();
                }
                else
                {
                    await this.TerminateAsync(flush ? TrackTerminal.Flush : TrackTerminal.Stop);
                }
                return;
        }
    }

    /// <summary>
    /// Takes a track the source asks to play: it joins the playing stream when it can, waits for its format or behind
    /// the current track, or starts at once
    /// </summary>
    /// <param name="start">The request</param>
    /// <returns>A task that completes once the track is placed</returns>
    private async Task OnStartAsync(TrackRequest start)
    {
        string server = start.Origin is FileOrigin ? "file" : "pushed";
        string path = string.Empty;
        if (start.Origin is HttpOrigin http)
        {
            // The request line of the source names the track; its query may carry what is not for the log
            server = http.Endpoint.ToString();
            string[] request = Encoding.ASCII.GetString(http.Request.Span).Split(' ', 3);
            if (request.Length > 1)
                path = request[1].Split('?', 2)[0];
        }
        PlaybackLog.TrackRequested(this._actor.Logger, server, path, start.Format.Label, start.Autoplay, start.AwaitsRelease);
        PendingGroupRequest? joined = null;
        if (this._next is null && !start.AwaitsRelease)
            joined = this.GroupRequest(start);

        if (joined is not null)
        {
            this._next = new NextTrack.PreparingGroup(TrackTask.LaunchGroupPrepare(this._actor, joined, null, this._tracks.Writer, this._cancel));
        }
        else if (this._next is not null)
        {
            this._writer.RefuseTrack();
        }
        else if (start.Format == SourceFormat.Pending)
        {
            this._next = new NextTrack.AwaitingFormat(start, null);
        }
        else
        {
            await this.PlayOrQueueAsync(start);
        }
    }

    /// <summary>
    /// Takes the release of the source of the waiting or the playing track
    /// </summary>
    /// <param name="metaint">The ICY metadata interval of the source</param>
    private void OnRelease(uint metaint)
    {
        PlaybackLog.ReleaseReceived(this._actor.Logger, metaint);
        switch (this._next)
        {
            case NextTrack.AwaitingFormat awaiting:
                this._next = awaiting with { Metaint = metaint };
                break;
            case NextTrack.AwaitingRelease awaiting:
                this._next = new NextTrack.PreparingGroup(TrackTask.LaunchGroupPrepare(this._actor, awaiting.Request, metaint, this._tracks.Writer, this._cancel));
                break;
            default:
                if (this._current is CurrentTrack track && this._pendingStop is null)
                    track.Release.TryWrite(metaint);
                break;
        }
    }

    /// <summary>
    /// Takes the format the source declares for the track that waits for it
    /// </summary>
    /// <param name="format">The format</param>
    /// <returns>A task that completes once the track is placed</returns>
    private async Task OnFormatAsync(SourceFormat format)
    {
        if (this._next is not NextTrack.AwaitingFormat awaiting)
        {
            PlaybackLog.FormatWithoutTrack(this._actor.Logger, format.Label);
            return;
        }

        this._next = null;
        TrackRequest start = awaiting.Start with { Format = format };
        PendingGroupRequest? joined = this.GroupRequest(start);
        if (joined is null)
        {
            await this.PlayOrQueueAsync(start);
        }
        else if (start.AwaitsRelease && awaiting.Metaint is null)
        {
            this._next = new NextTrack.AwaitingRelease(joined);
        }
        else
        {
            this._next = new NextTrack.PreparingGroup(TrackTask.LaunchGroupPrepare(this._actor, joined, awaiting.Metaint, this._tracks.Writer, this._cancel));
        }
    }

    /// <summary>
    /// The request of <paramref name="start"/> to join the playing stream, where it takes the next id, when nothing
    /// ends on the player and the stream can take its format
    /// </summary>
    /// <param name="start">The request of the track</param>
    /// <returns>The request to join the stream; <see langword="null"/> when the track cannot join it</returns>
    private PendingGroupRequest? GroupRequest(TrackRequest start)
    {
        if (this._pendingTerminal is not null || this._pendingStop is not null || !start.Format.IsPlayable)
            return null;

        if (this._current is not CurrentTrack track || track.Stream is not StreamState state || track.Finishing)
            return null;

        if (!state.Compatibility.Accepts(start.Format) || (track.Swap != SwapState.None && track.Swap != SwapState.Wanted))
            return null;

        track.Requests[track.NextTrackId] = start;
        return new PendingGroupRequest(start, track.StreamId, track.NextTrackId, state.Compatibility);
    }

    /// <summary>
    /// Starts the track at once when the player is free; otherwise it waits for the current stream to end, which
    /// closes after the tracks it has
    /// </summary>
    /// <param name="start">The request of the track</param>
    /// <returns>A task that completes once the track is started or queued</returns>
    private async Task PlayOrQueueAsync(TrackRequest start)
    {
        if (this._current is not null || this._pendingTerminal is not null)
        {
            this._next = new NextTrack.Ready(start, null);
            if (this._pendingStop is null)
                this._current?.FinishStream();
        }
        else
        {
            this._current = await TrackTask.SpawnAsync(start, null, this._actor, this._actor.AllocateEpoch(), this._tracks.Writer, this._cancel);
        }
    }

    /// <summary>
    /// Takes a volume of the source: an echo of a volume sent to it, a confirmation of the device volume, or a volume
    /// to apply on the player
    /// </summary>
    /// <param name="volume">The volume</param>
    /// <returns>A task that completes once the volume is taken</returns>
    private async Task OnVolumeAsync(SessionCommand.Volume volume)
    {
        ActivePlayer active = this._actor.Active;
        ILogger logger = this._actor.Logger;
        bool fixedLevel = volume.Fixed;
        Gains gains = new Gains((int)volume.Left, (int)volume.Right);
        // The output may have changed since the turn began: its first level finds the volume 0 in place
        await this.FollowOutputAsync(fixedLevel);
        if (!fixedLevel)
            this._levels.Received(volume);
        switch (this._musicServerVolume.Received(volume))
        {
            case VolumeEcho.Echo:
                PlaybackLog.VolumeEchoed(logger, Math.Max(gains.Left, gains.Right));
                return;
            // While the volume 0 of a new output is still to be sent, the echo is that of an earlier volume
            case VolumeEcho.Confirmation when !this._newOutput || !this._deviceVolumeUnreported:
                // The music server holds the device volume: LuxDSP stops capping its volumes
                PlaybackLog.LatestVolumeEchoed(logger, Math.Max(gains.Left, gains.Right));
                if (this._deviceVolume is Gains held && this._deviceLevel is int level)
                {
                    this._deviceVolume = null;
                    // A lower volume that passed since the device volume was sent, as of a mute, ends with it
                    if (!this._volumeReported && this._volume != held)
                        this.TakeVolume(held, level, false, false);
                    PlaybackLog.DeviceVolumeHeld(logger, held.Left, held.Right);
                    this._actor.Output.Held |= this._newOutput;
                    this._newOutput = false;
                    await this._actor.Registry.ClearDeviceVolumeAsync(active, held.Left, held.Right);
                }
                return;
        }

        // A fixed output level of the source holds the player at unity: a level set on the device gives way to it at
        // once
        if (fixedLevel)
        {
            if (this._deviceVolume is Gains device)
            {
                this._deviceVolume = null;
                PlaybackLog.DeviceVolumeReplaced(logger, device.Left, device.Right);
                await this._actor.Registry.ClearDeviceVolumeAsync(active, device.Left, device.Right);
            }
            this._newOutput = false;
            this._deviceVolumeUnreported = false;
            this._blockedVolume = null;
        }
        // Until the source holds the device volume, a higher gain is a level of the source older than the device, and
        // the device volume is told to the source again. A lower one passes and leaves the wait as it is: LMS lowers
        // the volume on its way back up to its own level when it mutes and fades.
        else if ((this._musicServerVolume.TwoWay || this._newOutput)
            && this._deviceVolume is Gains device
            && Math.Max(gains.Left, gains.Right) > Math.Min(device.Left, device.Right))
        {
            PlaybackLog.VolumeAboveDevice(logger, volume.Left, volume.Right);
            if (this._deviceLevel is not null && this._blockedVolume != gains)
                this._deviceVolumeUnreported = true;
            this._blockedVolume = gains;
            return;
        }

        // A repeat of the stored gains has nothing to apply, since every stored value is forwarded here or when the
        // next track is prepared
        if (this._volume != gains || this._sourceFixed != fixedLevel)
            this.TakeVolume(gains, volume.NeutralVolume, fixedLevel, false);
    }

    /// <summary>
    /// Makes a volume the one of the player: the playing track gets it at once, and the next ones when prepared
    /// </summary>
    /// <param name="gains">The gains of the two channels</param>
    /// <param name="neutralVolume">The neutral volume that goes with the gains</param>
    /// <param name="fixedLevel">The output level is fixed</param>
    /// <param name="reported">The volume is the one the player reported</param>
    /// <exception cref="InvalidOperationException">The player refused the volume</exception>
    private void TakeVolume(Gains gains, int neutralVolume, bool fixedLevel, bool reported)
    {
        this._volume = gains;
        this._sourceVolume = neutralVolume;
        this._sourceFixed = fixedLevel;
        this._volumeReported = reported;
        if (this._current is CurrentTrack track && track.Prepared)
        {
            PlaybackLog.VolumeForwarded(
                this._actor.Logger, track.Epoch.Value, gains.Left, gains.Right, neutralVolume, fixedLevel, reported);
            this.ApplyVolume(track.Epoch, gains, neutralVolume, fixedLevel, reported, "apply volume");
        }
    }

    /// <summary>
    /// Ends the current track on the source's <c>Stop</c> or <c>Flush</c>, dropping the reports not sent and the
    /// waiting track
    /// </summary>
    /// <param name="terminal">How the track ends</param>
    /// <returns>A task that completes once the track has ended</returns>
    private async Task TerminateAsync(TrackTerminal terminal)
    {
        PlaybackLog.ReportsCancelled(this._actor.Logger, terminal, this._pendingNotifications.Count);
        bool publishIdle = this._pendingStop is null
            && this._playbackState != PlaybackState.Ended
            && this._playbackState != PlaybackState.Failed;
        this._pendingNotifications.Clear();
        this._pendingObservation = null;
        this._pendingGroupTerminal = null;
        this._pendingStop = null;
        if (this._current is CurrentTrack current)
        {
            this._current = null;
            this._pendingTerminal = await this._actor.TerminateTrackAsync(current, terminal);
            this._idleOnTerminal = publishIdle && this._pendingTerminal is not null;
            if (publishIdle && this._pendingTerminal is null)
            {
                // A cancelled Prepare that was never announced has no player receipt to await
                this.PublishPlayback(PlaybackState.Idle, null, s_noIssues);
                this._report = default;
                this._playbackState = PlaybackState.Idle;
            }
        }

        this._live = null;
        this._lastElapsed = 0;
        NextTrack? waiting = this._next;
        this._next = null;
        await CancelNextAsync(waiting);
    }

    /// <summary>
    /// Drops the tracks the source sent after the one being heard, which plays to its end. A track that starts next
    /// joins the stream while the chain has read nothing of them; past that the stream closes, and the player stops
    /// where they begin.
    /// </summary>
    /// <returns>A task that completes once the tracks are dropped</returns>
    private async Task WithdrawNextAsync()
    {
        NextTrack? waiting = this._next;
        this._next = null;
        if (this._current is CurrentTrack track && track.Stream is StreamState state && this._pendingStop is null)
        {
            uint now = this._actor.Active.Handle.PlayerJiffies();
            ulong position = PositionAt(track, this._live, now) ?? this._report.Position;
            Withdrawal left = await state.Handle.WithdrawAsync(track.Epoch, position);
            ulong last = left.Kept ?? track.ReachedTrackId ?? track.LastTrackId;
            // The next track takes an id of its own: what a withdrawn one still reports is told apart
            for (ulong trackId = last + 1; trackId <= track.NextTrackId; trackId++)
                track.Withdrawn.Add(trackId);
            track.NextTrackId++;
            track.LastTrackId = last;
            track.PendingSources.ExceptWith(track.Withdrawn);
            state.Signal.Joined.RemoveAll(joined => track.Withdrawn.Contains(joined.TrackId));
            foreach (ulong trackId in track.Withdrawn)
                track.PendingSourceCounters.Remove(trackId);
            if (left.CutAt is ulong cut)
            {
                track.CutAt = cut;
                track.FinalPosition = new WireU64(Math.Min(cut, track.FinalPosition?.Value ?? cut));
            }
            track.Finishing = left.Closed;
            // An output that stops at a cut plays nothing past it: the track that starts next opens its own stream
            if (!left.Open || track.CutAt is not null)
                track.FinishStream();
            // The end of the last track went by as that of a track another one follows
            if (left.Kept is null)
            {
                PlaybackState playing = this._playbackState ?? PlaybackState.Playing;
                this.QueueGroupBoundaries(track, [new TimelineEvent.TrackEnded(last)], playing, this._report);
            }
            this.ScheduleFinish();
        }
        await CancelNextAsync(waiting);
    }

    /// <summary>
    /// Ends the epoch where the audio of a withdrawn track begins, as if the output had run out there
    /// </summary>
    /// <param name="track">The current track</param>
    /// <param name="cut">The output position that audio begins at</param>
    private void EndAtCut(CurrentTrack track, ulong cut)
    {
        this.PublishPlayback(PlaybackState.Ended, null, s_noIssues);
        this._playbackState = PlaybackState.Ended;
        this._pendingObservation = PendingGroupObservation.Merge(
            this._pendingObservation, track.Epoch, cut, PlaybackState.Ended);
    }

    /// <summary>
    /// Whether <paramref name="trackEvent"/> belongs to a track withdrawn from <paramref name="track"/>
    /// </summary>
    /// <param name="track">The current track</param>
    /// <param name="trackEvent">The event</param>
    /// <returns>Whether its track was withdrawn</returns>
    private static bool IsWithdrawn(CurrentTrack track, TrackEvent trackEvent)
    {
        ulong? trackId = trackEvent switch
        {
            TrackEvent.Connected connected => connected.TrackId,
            TrackEvent.GroupSourceComplete complete => complete.TrackId,
            TrackEvent.NextGroupPrepared prepared => prepared.Track.TrackId,
            TrackEvent.GroupPromoted promoted => promoted.TrackId,
            TrackEvent.GroupBreak broken => broken.TrackId,
            _ => null,
        };
        return trackId is ulong id && track.Withdrawn.Contains(id);
    }

    /// <summary>
    /// Applies an event of the track task; an event of a stream that is not the current one, or of a withdrawn track,
    /// is let go
    /// </summary>
    /// <param name="trackEvent">The event</param>
    /// <param name="streamId">The stream of the current track, if any</param>
    /// <returns>A task that completes once the event is applied or let go</returns>
    private async Task OnTrackEventAsync(TrackEvent trackEvent, WireU64? streamId)
    {
        if (streamId == trackEvent.Stream && this._current is CurrentTrack track && !IsWithdrawn(track, trackEvent))
        {
            switch (trackEvent)
            {
                case TrackEvent.Connected connected:
                    if (track.SourceBytes is null)
                    {
                        track.SourceBytes = connected.SourceBytes;
                    }
                    else
                    {
                        track.PendingSourceCounters[connected.TrackId] = connected.SourceBytes;
                    }
                    if (connected.Response is not null)
                        this._writer.SourceResponse(connected.Response);
                    this._pendingNotifications.Push(
                        streamId,
                        new SessionEvent(SessionEventKind.SourceConnected, track.Requests[connected.TrackId]),
                        this._report);
                    return;
                case TrackEvent.StreamReady ready:
                    track.Stream = ready.State;
                    return;
                case TrackEvent.Buffered:
                    // Without autostart the source waits for STMl to start playback, also for several players together
                    if (!track.Autoplay)
                        this._pendingNotifications.Push(
                            streamId, new SessionEvent(SessionEventKind.BufferReady, track.Requests[1]), this._report);
                    return;
                case TrackEvent.Prepared prepared:
                    if (track.Epoch != prepared.Epoch)
                        break;

                    await this.OnPreparedAsync(track, prepared);
                    return;
                case TrackEvent.Swapping swapping:
                    this.OnSwapping(track, swapping);
                    return;
                case TrackEvent.SwapRefused refused:
                    if (track.EndSwap(refused.Epoch) is SwappedChain refusedChain)
                    {
                        PlaybackLog.ChainSwapRefused(this._actor.Logger);
                        track.Setup = refusedChain.Setup;
                    }
                    return;
                case TrackEvent.GroupSourceComplete sourceComplete:
                    PlaybackLog.GroupSourceComplete(this._actor.Logger, sourceComplete.TrackId);
                    this._report.SourceBytes = sourceComplete.SourceBytes;
                    track.PendingSources.Remove(sourceComplete.TrackId);
                    if (!track.BoundarySeen)
                    {
                        track.HeldSourceCompletes.Add(sourceComplete.TrackId);
                    }
                    else
                    {
                        this._pendingNotifications.Push(
                            streamId,
                            new SessionEvent(SessionEventKind.SourceComplete, track.Requests[sourceComplete.TrackId]),
                            this._report);
                    }
                    this.ScheduleFinish();
                    return;
                case TrackEvent.NextGroupPrepared nextPrepared:
                    await this.OnNextGroupPreparedAsync(track, nextPrepared);
                    return;
                case TrackEvent.GroupPromoted promoted:
                    if (this._next is not NextTrack.QueuedGroup queued || queued.TrackId != promoted.TrackId)
                        break;

                    this._next = null;
                    if (track.PendingSourceCounters.Remove(promoted.TrackId, out TransportCounter? counter))
                        track.SourceBytes = counter;
                    return;
                case TrackEvent.GroupBreak broken:
                    await this.OnGroupBreakAsync(broken);
                    return;
                case TrackEvent.Metadata metadata:
                    this._writer.Metadata(metadata.Bytes);
                    return;
                case TrackEvent.ProductionComplete productionComplete:
                    StreamOutcome outcome = productionComplete.Outcome;
                    PlaybackLog.ProductionComplete(this._actor.Logger, outcome.NextSequence.Value, outcome.OutputBytes, outcome.SourceBytes);
                    this._report.SourceBytes = outcome.SourceBytes;
                    track.FinalPosition = track.CutAt is ulong cut && cut < outcome.EndPosition.Value
                        ? new WireU64(cut)
                        : outcome.EndPosition;
                    track.Failure = outcome.Failure;
                    if (this._pendingStop is null && this._playbackState == PlaybackState.Ended)
                        this._pendingObservation = PendingGroupObservation.Merge(this._pendingObservation, track.Epoch, this._report.Position, PlaybackState.Ended);
                    return;
                case TrackEvent.Failed failed:
                    PlaybackLog.PipelineFailed(this._actor.Logger, failed.Message);
                    this.StopOnFailure(track, streamId, TrackFailure.PipelineFailed, failed.Issues);
                    return;
            }
        }

        await trackEvent.DiscardAsync();
    }

    /// <summary>
    /// Takes the epoch the player has prepared: applies the volume, starts it when asked, sends the controls held for
    /// it and shows its signal path
    /// </summary>
    /// <param name="track">The current track</param>
    /// <param name="prepared">The event of the epoch prepared</param>
    /// <returns>A task that completes once the epoch is taken</returns>
    /// <exception cref="InvalidOperationException">The player refused a command; the event stays unacknowledged</exception>
    private async Task OnPreparedAsync(CurrentTrack track, TrackEvent.Prepared prepared)
    {
        ActivePlayer active = this._actor.Active;
        try
        {
            await this.FollowOutputAsync(this._sourceFixed);
            if (this._volume is Gains volume)
            {
                PlaybackLog.VolumeForwarded(this._actor.Logger, prepared.Epoch.Value, volume.Left, volume.Right, this._sourceVolume, this._sourceFixed, this._volumeReported);
                this.ApplyVolume(prepared.Epoch, volume, this._sourceVolume, this._sourceFixed, this._volumeReported, "apply volume before playback");
            }

            if (track.StartsPrepared)
            {
                try
                {
                    active.Handle.Start(prepared.Epoch);
                }
                catch (PlayerHandleException error)
                {
                    throw PlayerActor.HandleFailure(error);
                }
            }

            while (track.DeferredControlQueue.TryDequeue(out Transport control))
                control.Send(active.Handle, prepared.Epoch, this._finiteControls);
            track.Prepared = true;
            this._report.Epoch = prepared.Epoch;
            this._outputRate = PipelineFormat.OutputRate(prepared.Format);
            if (track.Stream is StreamState stream)
            {
                stream.Signal.Command = prepared.Command;
                this._actor.Registry.SetSignalPath(
                    active.Id,
                    active.Generation,
                    track.Setup.Profile,
                    stream.Signal.Presence(prepared.Epoch, prepared.Format, stream.Handle.Meters));
            }
            prepared.Acknowledged.TrySetResult();
        }
        finally
        {
            // A failure leaves the event unacknowledged: the stream stops
            prepared.Acknowledged.TrySetCanceled();
        }
    }

    /// <summary>
    /// Takes the swap the stream is about to make: the track moves to the new epoch with the chain of the swap in
    /// flight; a swap that is not the one in flight is refused
    /// </summary>
    /// <param name="track">The current track</param>
    /// <param name="swapping">The event of the swap</param>
    private void OnSwapping(CurrentTrack track, TrackEvent.Swapping swapping)
    {
        if (track.EndSwap(swapping.Epoch) is not SwappedChain chain)
        {
            swapping.Acknowledged.TrySetCanceled();
            return;
        }

        PlaybackLog.ChainSwap(this._actor.Logger, track.Epoch.Value, swapping.Epoch.Value);
        track.MoveTo(swapping.Epoch);
        track.Setup = chain.Setup;
        track.FinalPosition = null;
        track.CutAt = null;
        if (track.Stream is StreamState stream)
        {
            stream.Compatibility = chain.Compatibility;
            // Tracks may have joined or started during the swap
            chain.Signal.Source = stream.Signal.Source;
            chain.Signal.Joined = stream.Signal.Joined;
            stream.Signal = chain.Signal;
        }
        this._pendingObservation = null;
        swapping.Acknowledged.TrySetResult();
    }

    /// <summary>
    /// Queues the prepared next track in the stream of <paramref name="track"/>; a track nobody waits for any more is
    /// closed
    /// </summary>
    /// <param name="track">The current track</param>
    /// <param name="prepared">The event of the prepared track</param>
    /// <returns>A task that completes once the track is queued or closed</returns>
    /// <exception cref="InvalidOperationException">The stream cannot take the track</exception>
    private async Task OnNextGroupPreparedAsync(CurrentTrack track, TrackEvent.NextGroupPrepared prepared)
    {
        if (this._next is not NextTrack.PreparingGroup preparing)
        {
            await prepared.Track.ShutdownAsync();
            return;
        }

        this._next = null;
        await preparing.Preparation.JoinAsync();
        if (track.Stream is not StreamState state)
        {
            await prepared.Track.ShutdownAsync();
            throw new InvalidOperationException("stream handle disappeared");
        }

        if (state.Compatibility != prepared.Compatibility)
        {
            await prepared.Track.ShutdownAsync();
            throw new InvalidOperationException("prepared next track is incompatible with the stream");
        }

        ulong enqueued = prepared.Track.TrackId;
        track.NextTrackId = enqueued == ulong.MaxValue ? enqueued : enqueued + 1;
        track.LastTrackId = enqueued;
        track.PendingTrackEndsReady = true;
        await state.Handle.EnqueueAsync(prepared.Track);
        state.Signal.Joined.Add(new JoinedSource(enqueued, prepared.Source));
        track.PendingSources.Add(enqueued);
        this._next = new NextTrack.QueuedGroup(enqueued);
        // As for a track that opens a stream: the decoder is ready
        if (!prepared.Autoplay)
            this._pendingNotifications.Push(
                track.StreamId, new SessionEvent(SessionEventKind.BufferReady, track.Requests[enqueued]), this._report);
    }

    /// <summary>
    /// Takes a track the stream cannot take: it starts its own stream once the current one has ended
    /// </summary>
    /// <param name="broken">The event of the track</param>
    /// <returns>A task that completes once the track waits behind the current one</returns>
    private async Task OnGroupBreakAsync(TrackEvent.GroupBreak broken)
    {
        NextTrack? next = this._next;
        this._next = null;
        if (next is NextTrack.PreparingGroup preparing)
        {
            await preparing.Preparation.JoinAsync();
        }
        else
        {
            await CancelNextAsync(next);
        }

        this._next = new NextTrack.Ready(broken.Start, broken.Opened);
        if (this._pendingStop is null)
            this._current?.FinishStream();
    }

    /// <summary>
    /// Takes the next message of the player, if one is there
    /// </summary>
    /// <param name="playerEvents">The messages of the player</param>
    /// <param name="streamId">The stream of the current track, if any</param>
    /// <returns>Whether a message was there, once it is applied</returns>
    /// <exception cref="InvalidOperationException">
    /// The player is gone, rejected a control or failed fatally
    /// </exception>
    private async Task<bool> TakePlayerMessageAsync(PlayerFeed playerEvents, WireU64? streamId)
    {
        ControlMessage? message;
        try
        {
            message = playerEvents.TryRecv();
        }
        catch (PlayerHandleException error)
        {
            throw PlayerActor.HandleFailure(error);
        }

        if (message is null)
            return false;

        await this.OnPlayerEventAsync(message, streamId);
        return true;
    }

    /// <summary>
    /// Applies a message of the player
    /// </summary>
    /// <param name="message">The message</param>
    /// <param name="streamId">The stream of the current track, if any</param>
    /// <returns>A task that completes once the message is applied</returns>
    /// <exception cref="InvalidOperationException">The player rejected a control or failed fatally</exception>
    private async Task OnPlayerEventAsync(ControlMessage message, WireU64? streamId)
    {
        ILogger logger = this._actor.Logger;
        switch (message)
        {
            // A button of the remote the player sent goes to the source as is
            case ControlMessage.Ir ir:
                PlaybackLog.RemoteButton(logger, ir.Code);
                this._writer.Ir(ir.Code, ir.PlayerJiffies);
                break;
            case ControlMessage.Prepared prepared:
                this._playerPrepared = prepared.Epoch;
                break;
            case ControlMessage.DeviceVolumeChanged changed:
                await this.OnDeviceVolumeChangedAsync(changed.NeutralVolume);
                break;
            // The volume sent, not the level the player took from its device while it opened
            case ControlMessage.VolumeApplied applied when this._volume == new Gains(applied.LeftGainQ16_16, applied.RightGainQ16_16):
                this._actor.Output.Applied = true;
                break;
            case ControlMessage.PlaybackStatus status:
                if (this._current is not CurrentTrack track || track.Epoch != status.Epoch || track.Failed)
                    break;

                // The player closed the epoch on an output fault: the track fails like a failed pipeline, unless the
                // output had already finished
                if (status.State != PlaybackState.Failed)
                {
                    this.OnPlaybackStatus(status, track);
                }
                else if (this._playbackState == PlaybackState.Ended)
                {
                    PlaybackLog.FailedAfterEnd(logger, status.Epoch.Value);
                }
                else
                {
                    this.StopOnFailure(track, streamId, TrackFailure.PlayerOutputFailed, new List<Issue>());
                }
                break;
            case ControlMessage.Flushed flushed when this._pendingTerminal == flushed.Epoch:
            case ControlMessage.Stopped stopped when this._pendingTerminal == stopped.Epoch:
                this._pendingTerminal = null;
                this._finiteControls.Clear();
                this._report = default;
                this._live = null;
                this._lastElapsed = 0;
                if (this._idleOnTerminal)
                {
                    this._idleOnTerminal = false;
                    this.PublishPlayback(PlaybackState.Idle, null, s_noIssues);
                }
                this._playbackState = null;
                break;
            case ControlMessage.ControlResult result:
                this.OnControlResult(result, streamId);
                break;
            case ControlMessage.Error error:
                if (error.Fatal)
                    throw new InvalidOperationException($"player fatal error: {error.Message}");

                PlaybackLog.PlayerError(logger, error.Epoch.Value, error.Code, error.Message);
                // An epoch that fails after its Stop or Flush has been sent ends with the player's reason, unless the
                // track had already failed
                if (this._pendingTerminal == error.Epoch && this._playbackState != PlaybackState.Failed)
                {
                    this.PublishPlayback(PlaybackState.Ended, TrackFailure.PlayerOutputFailed, s_noIssues);
                    this._idleOnTerminal = false;
                }
                break;
        }
    }

    /// <summary>
    /// Takes a level set on the device of the player as its volume, to tell the source, which answers with the volumes
    /// it held meanwhile and then with the device volume: none of them reaches the player above the device
    /// </summary>
    /// <param name="neutralVolume">The neutral volume of the level</param>
    /// <returns>A task that completes once the level is taken or let go</returns>
    private async Task OnDeviceVolumeChangedAsync(int neutralVolume)
    {
        int gain = this._actor.Active.Handle.DeviceGain(neutralVolume);
        PlaybackLog.DeviceVolumeChanged(this._actor.Logger, neutralVolume, gain);
        // A fixed output level of the source holds the player at unity: the level goes neither to the source nor stays
        // on the player
        if (this._sourceFixed)
        {
            if (this._current is CurrentTrack track && track.Prepared)
            {
                PlaybackLog.BackToFixedLevel(this._actor.Logger, track.Epoch.Value);
                Gains unity = new Gains(ProtocolLimits.UnityGainQ16_16, ProtocolLimits.UnityGainQ16_16);
                this.ApplyVolume(track.Epoch, unity, ProtocolLimits.MaxVolume, true, false, "apply volume");
            }
            return;
        }

        // The level a device was left at was not set on this output, and a music server that cannot be told the level
        // of a new output would go back over it: the volume in force stays
        OutputLevel output = this._actor.Output;
        if (output.Untouched || (this._newOutput && !this._musicServerVolume.TwoWay))
        {
            await this._actor.Registry.ClearDeviceVolumeAsync(this._actor.Active, gain, gain);
            return;
        }

        if (this._deviceVolume is null || this._deviceLevel != neutralVolume)
        {
            output.Held |= this._newOutput;
            this._newOutput = false;
            this._deviceVolume = new Gains(gain, gain);
            this._deviceLevel = neutralVolume;
            this._deviceVolumeUnreported = true;
        }
    }

    /// <summary>
    /// Takes the result of a finite control: the end of a timed resume goes to the source, a rejection ends the
    /// session
    /// </summary>
    /// <param name="result">The result</param>
    /// <param name="streamId">The stream of the current track, if any</param>
    /// <exception cref="InvalidOperationException">The player rejected the control</exception>
    private void OnControlResult(ControlMessage.ControlResult result, WireU64? streamId)
    {
        // Nothing follows an applied control but its completion: forgetting it here makes a repeated result harmless
        if (!this._finiteControls.Remove(result.CommandId.Value, out FiniteControl kind))
            return;

        switch (result.Phase)
        {
            case ControlPhase.Applied when kind == FiniteControl.ResumeAt:
                this._pendingNotifications.Push(
                    streamId, new SessionEvent(SessionEventKind.Resumed, this._current?.ReachedRequest), this._report);
                break;
            case ControlPhase.Rejected:
                throw new InvalidOperationException($"player rejected finite control {result.CommandId.Value}: {result.Error?.ToString() ?? "none"}");
        }
    }

    /// <summary>
    /// Applies a status of the playing epoch of <paramref name="track"/>
    /// </summary>
    /// <param name="status">The status</param>
    /// <param name="track">The current track</param>
    /// <exception cref="InvalidOperationException">The player's figures do not hold together</exception>
    private void OnPlaybackStatus(ControlMessage.PlaybackStatus status, CurrentTrack track)
    {
        ActivePlayer active = this._actor.Active;
        OutputBuffer buffer;
        AudioFormat? format = null;
        WireU64? capacity = null;
        // One snapshot, so the format and the buffer describe the same instant
        if (active.Handle.ReportingState(status.Epoch) is EpochReporting reporting)
        {
            buffer = ProjectOutputBuffer(reporting.Format, status.BufferedUnits.Value, reporting.TotalGranted, status.TotalConsumedBytes.Value);
            format = reporting.Format;
            // The projection counts PCM and Opus in eighths of a frame
            capacity = new WireU64(reporting.Format is AudioFormat.Dsd ? buffer.Size : buffer.Size / 8);
        }
        else
        {
            buffer = new OutputBuffer(0, 0);
        }

        this._actor.Registry.SetPlaybackStatus(
            active.Id,
            active.Generation,
            new PlaybackPresence(
                State: status.State,
                Position: status.Position,
                PositionQuality: status.PositionQuality,
                OutputFormat: format,
                BufferedUnits: status.BufferedUnits,
                BufferCapacityUnits: capacity,
                Underruns: 0,
                ErrorCode: null,
                Issues: s_noIssues),
            new ReportedUnderruns(status.Epoch.Value, status.Underruns.Value));
        this._playbackState = status.State;
        if (status.State == PlaybackState.Playing)
            track.TimedResume = null;
        this._report = this._report with
        {
            Epoch = status.Epoch,
            Position = status.Position.Value,
            SourceBytes = track.SourceBytes?.Bytes ?? this._report.SourceBytes,
            OutputBufferSize = buffer.Size,
            OutputBufferFullness = buffer.Fullness,
        };
        bool positioned = status.PositionQuality == PositionQuality.Measured || status.PositionQuality == PositionQuality.Estimated;
        if (positioned && this._outputRate is uint rate)
        {
            // A player that has the end of the stream reports draining, also while it is paused
            bool running = status.State == PlaybackState.Playing
                || (status.State == PlaybackState.Draining && track.Running);
            this._live = new Live(status.Epoch, status.Position.Value, status.ObservedJiffies, running, rate);
        }
        else if (this._live is Live live && live.Epoch == status.Epoch)
        {
            // Without a position the track time stays at the last one
            this._live = live with { Running = false };
        }
        else
        {
            this._live = null;
        }

        if (this._pendingStop is null)
            this._pendingObservation = PendingGroupObservation.Merge(this._pendingObservation, status.Epoch, status.Position.Value, status.State);

        // A player that stays dry for two statuses waits on what the chain holds: a last track shorter than that never
        // starts
        bool dry = status.BufferedUnits.Value == 0;
        bool wasDry = track.Dry;
        track.Dry = dry;
        track.PlayerBuffered = status.BufferedUnits.Value;
        if (dry
            && wasDry
            && track.PendingSources.Count == 0
            && this._pendingStop is null
            && this._next is null
            && status.State != PlaybackState.Ended
            && status.State != PlaybackState.Failed)
        {
            track.FinishStream();
        }
        this.ScheduleFinish();
    }

    /// <summary>
    /// Sends the first queued notification into the reserved room, unless it belongs to an obsolete stream
    /// </summary>
    /// <param name="streamId">The stream of the current track, if any</param>
    /// <returns>Whether the notification took the room</returns>
    private bool SendNotification(WireU64? streamId)
    {
        PendingStat notification = this._pendingNotifications.Queue.Peek();
        if (notification.Stream is WireU64 stream && stream != streamId)
        {
            PlaybackLog.ObsoleteReport(this._actor.Logger, stream.Value);
            this._pendingNotifications.Queue.Dequeue();
            return false;
        }

        // Jiffies and elapsed hold for the instant of sending
        PlaybackReport report = notification.Report;
        report.PlayerJiffies = this._actor.Active.Handle.PlayerJiffies();
        if (ElapsedAt(this._current, this._live, report.PlayerJiffies) is uint elapsed)
            this._lastElapsed = elapsed;
        report.ElapsedMs = this._lastElapsed;
        report.HeardMs = ElapsedAt(this._current, this._live, this._live?.ObservedJiffies ?? 0) ?? this._lastElapsed;
        // As squeezelite-R2, the stream buffer as it is when the report goes out
        if (this._current?.Stream is StreamState state)
        {
            (report.StreamBufferSize, report.StreamBufferFullness) = state.Handle.StreamBuffer();
        }
        else
        {
            report.StreamBufferSize = FrontBuffer.MinStreamBufferBytes;
            report.StreamBufferFullness = 0;
        }
        this._writer.Send(notification.Event, report);
        this._pendingNotifications.Queue.Dequeue();
        return true;
    }

    /// <summary>
    /// Turns the pending observation of the player into group boundary notifications, and shows the track that
    /// started in the signal path
    /// </summary>
    /// <param name="observation">The pending observation</param>
    private void ObserveGroup(PendingGroupObservation observation)
    {
        this._pendingObservation = null;
        ulong? started = null;
        (StreamMeters Meters, uint Milliseconds)? heard = null;
        if (this._current is CurrentTrack track && track.Epoch == observation.Epoch && track.Stream is StreamState state)
        {
            // The track time at the observed instant stays valid after the end of the epoch, for the notifications
            // that follow it: after the last end the track is gone, and the previous one holds
            uint? elapsed = this._live is Live earlier ? ElapsedAt(track, earlier, earlier.ObservedJiffies) : null;
            Observation observed = state.Handle.Observe(observation.Epoch, observation.Position, observation.State == PlaybackState.Ended);
            if (this._live is Live live && ElapsedAt(track, live, live.ObservedJiffies) is uint after)
                elapsed = after;
            if (elapsed is uint milliseconds)
            {
                this._lastElapsed = milliseconds;
                heard = (state.Handle.Meters, milliseconds);
            }

            PlaybackReport report = this._report with { Epoch = observation.Epoch, Position = observation.Position };
            for (int index = observed.Events.Count - 1; index >= 0; index--)
            {
                if (observed.Events[index] is TimelineEvent.TrackStarted startedEvent)
                {
                    started = startedEvent.TrackId;
                    break;
                }
            }

            this.QueueGroupBoundaries(track, observed.Events, observation.State, report);
            this.ScheduleFinish();
            if (observed.HasMore)
            {
                this._pendingObservation = observation;
            }
            else if (observation.State == PlaybackState.Ended)
            {
                this._pendingGroupTerminal = observation;
            }
        }

        if (started is ulong trackId && this._current is CurrentTrack current && current.Stream is StreamState playing)
        {
            StreamMeters meters = playing.Handle.Meters;
            meters.SetPlaying(trackId);
            if (playing.Signal.StartTrack(trackId) && current.Prepared)
            {
                ActivePlayer active = this._actor.Active;
                this._actor.Registry.SetSignalPath(
                    active.Id,
                    active.Generation,
                    current.Setup.Profile,
                    playing.Signal.Presence(current.Epoch, playing.Compatibility.Output, meters));
            }
        }

        // After the start, so that the time belongs to the track that started
        heard?.Meters.Hear(heard.Value.Milliseconds, this._live?.Running == true);
    }

    /// <summary>
    /// Decides whether the observed end of the epoch ends the stream, failing it on a held pipeline error
    /// </summary>
    /// <param name="observation">The observed end of the epoch</param>
    /// <param name="streamId">The stream of the current track, if any</param>
    private void SettleGroupTerminal(PendingGroupObservation observation, WireU64? streamId)
    {
        this._pendingGroupTerminal = null;
        if (this._current is not CurrentTrack track
            || track.Epoch != observation.Epoch
            || track.PendingTrackEnds.Count != 0
            || track.FinalPosition is not WireU64 end
            || observation.Position < end.Value)
        {
            return;
        }

        // A source of the stream failed: that of a withdrawn track does not count
        if (track.Failure is Exception error && track.PendingSources.Count > 0)
        {
            track.Failure = null;
            PlaybackLog.PipelineFailed(this._actor.Logger, error.Message);
            // The sources are read in order: the one that failed is the first not complete
            this.FailTrack(
                track, track.Requests[track.PendingSources.Min()], streamId, TrackFailure.PipelineFailed,
                ConversionRefusal.IssuesOf(error));
            // The output has run out, as squeezelite-R2 reports it after a decoder error
            bool ended = track.OutputEnded;
            track.OutputEnded = true;
            if (!ended)
                this._pendingNotifications.Push(
                    streamId, new SessionEvent(SessionEventKind.TrackEnded, track.ReachedRequest), this._report);
            this._playbackState = PlaybackState.Failed;
        }
        this._pendingStop = observation.Epoch;
    }

    /// <summary>
    /// Sets when the stream closes. The chain holds the end of the last track until its input closes. With every
    /// source read and no track to join, the stream closes once the player has reached the last track, whose
    /// <c>STMs</c> gives LMS its turn to send the next one, at the last instant that still brings that end to the
    /// player before it runs out of what the player, the delivery and the front hold: as squeezelite takes the next
    /// track until its output runs out. An output that goes on with a withdrawn track ends instead where that begins.
    /// </summary>
    private void ScheduleFinish()
    {
        if (this._current is not CurrentTrack track)
            return;

        track.FinishAt = null;
        if (track.CutAt is ulong cut)
        {
            if (this._pendingStop is null
                && this._playbackState != PlaybackState.Ended
                && this._live is Live { Running: true } live
                && PositionAt(track, live, this._actor.Active.Handle.PlayerJiffies()) is ulong position)
            {
                double ahead = cut > position ? (double)(cut - position) / live.RateHz : 0.0;
                double wait = ahead + s_clockTick.TotalSeconds;
                track.FinishAt = Stopwatch.GetTimestamp() + (long)(wait * Stopwatch.Frequency);
            }
            return;
        }
        if (!track.Finishing
            && track.PendingSources.Count == 0
            && this._pendingStop is null
            && this._next is null
            && this._playbackState == PlaybackState.Playing
            && track.ReachedTrackId is ulong reached
            && reached >= track.LastTrackId
            && this._outputRate is uint rate
            && track.Stream is StreamState stream)
        {
            StreamMeters meters = stream.Handle.Meters;
            StreamView view = meters.View();
            double left = (double)track.PlayerBuffered / rate + (view.Front.HeldMs + view.OutputQueueMs) / 1000.0;
            double flush = meters.ChainFlushSeconds();
            PlaybackLog.CloseScheduled(this._actor.Logger, left, flush);
            double wait = Math.Max(Math.Max(left - flush, 0.0) - s_finishMargin.TotalSeconds, 0.0);
            track.FinishAt = Stopwatch.GetTimestamp() + (long)(wait * Stopwatch.Frequency);
        }
    }

    /// <summary>
    /// Stops the epoch at the terminal fence, once its notifications are out
    /// </summary>
    /// <param name="epoch">The epoch of the fence</param>
    /// <returns>A task that completes once the track is stopped</returns>
    private async Task StopAtFenceAsync(WireU64 epoch)
    {
        this._pendingStop = null;
        if (this._current is CurrentTrack track)
        {
            this._current = null;
            Debug.Assert(track.Epoch == epoch, "the fence belongs to the current epoch");
            this._pendingTerminal = await this._actor.TerminateTrackAsync(track, TrackTerminal.Stop);
            // A natural end or a pipeline failure stays visible after the cleanup
            if (this._pendingTerminal is null)
                this._playbackState = null;
        }
    }

    /// <summary>
    /// Fails the track and stops its epoch once the failure is out, dropping the observations still to report
    /// </summary>
    /// <param name="track">The current track</param>
    /// <param name="streamId">The stream of the track</param>
    /// <param name="failure">Where the track failed</param>
    /// <param name="issues">Why the conversion refused the track</param>
    private void StopOnFailure(CurrentTrack track, WireU64? streamId, TrackFailure failure, List<Issue> issues)
    {
        this.FailTrack(track, track.ReachedRequest, streamId, failure, issues);
        this._playbackState = PlaybackState.Failed;
        this._pendingObservation = null;
        this._pendingGroupTerminal = null;
        this._pendingStop = track.Epoch;
    }

    /// <summary>
    /// Fails the track, in the pipeline or in the player's output: <c>STMn</c> to the source. The failure replaces the
    /// track ends not announced yet.
    /// </summary>
    /// <param name="track">The current track</param>
    /// <param name="failed">The request of the track of its stream that failed</param>
    /// <param name="streamId">The stream of the track</param>
    /// <param name="failure">Where the track failed</param>
    /// <param name="issues">Why the conversion refused the track</param>
    private void FailTrack(
        CurrentTrack track, TrackRequest failed, WireU64? streamId, TrackFailure failure, List<Issue> issues)
    {
        this.PublishPlayback(PlaybackState.Failed, failure, issues);
        track.Failed = true;
        this._pendingNotifications.CancelTerminals(track.PendingTrackEnds.Count);
        track.PendingTrackEnds.Clear();
        track.PendingTrackEndsReady = false;
        this._pendingNotifications.Push(streamId, new SessionEvent(SessionEventKind.Failed, failed), this._report);
    }

    /// <summary>
    /// Shows the player without an output: idle, ended or failed
    /// </summary>
    /// <param name="state">What the player is doing</param>
    /// <param name="failure">Where the track failed, if it did</param>
    /// <param name="issues">Why the conversion refused the track</param>
    private void PublishPlayback(PlaybackState state, TrackFailure? failure, List<Issue> issues)
    {
        ActivePlayer active = this._actor.Active;
        this._actor.Registry.SetPlaybackStatus(
            active.Id,
            active.Generation,
            new PlaybackPresence(
                State: state,
                Position: new WireU64(0),
                PositionQuality: PositionQuality.Unavailable,
                OutputFormat: null,
                BufferedUnits: new WireU64(0),
                BufferCapacityUnits: null,
                Underruns: 0,
                ErrorCode: failure,
                Issues: issues),
            null);
    }

    /// <summary>
    /// Applies a volume to <paramref name="epoch"/> on the player; a refusal fails with <paramref name="context"/>
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <param name="gains">The gains of the two channels</param>
    /// <param name="neutralVolume">The neutral volume that goes with the gains</param>
    /// <param name="fixedLevel">The output level is fixed</param>
    /// <param name="reported">The volume is the one the player reported</param>
    /// <param name="context">What the failure names</param>
    /// <exception cref="InvalidOperationException">The player refused the volume</exception>
    private void ApplyVolume(WireU64 epoch, Gains gains, int neutralVolume, bool fixedLevel, bool reported, string context)
    {
        try
        {
            this._actor.Active.Handle.Volume(epoch, gains.Left, gains.Right, neutralVolume, fixedLevel, reported);
        }
        catch (PlayerHandleException error)
        {
            InvalidOperationException failure = PlayerActor.HandleFailure(error);
            throw new InvalidOperationException($"{context}: {failure.Message}", failure);
        }
    }

    /// <summary>
    /// Queues the session reports for the track boundaries the player passed
    /// </summary>
    /// <param name="track">The current track</param>
    /// <param name="events">The boundaries passed</param>
    /// <param name="state">The state observed</param>
    /// <param name="report">The playback state at the observation</param>
    private void QueueGroupBoundaries(
        CurrentTrack track, List<TimelineEvent> events, PlaybackState state, PlaybackReport report)
    {
        WireU64 stream = track.StreamId;
        // Entry requires zero pending slots. At most 256 events each consume one slot, either a ready report or a
        // deferred terminal reservation, plus the STMd held until the first boundary (one: the music server waits for
        // it before the next track).
        foreach (TimelineEvent boundary in events)
        {
            ulong trackId = boundary.TrackId;
            track.ReachedTrackId = track.ReachedTrackId is ulong reached ? Math.Max(reached, trackId) : trackId;
            if (boundary is TimelineEvent.TrackStarted)
            {
                PlaybackLog.GroupTrackStarted(this._actor.Logger, trackId);
                this._pendingNotifications.Push(
                    stream, new SessionEvent(SessionEventKind.Started, track.Requests[trackId]), report);
                track.OutputEnded = false;
            }

            if (!track.BoundarySeen)
            {
                track.BoundarySeen = true;
                foreach (ulong held in track.HeldSourceCompletes)
                    this._pendingNotifications.Push(
                        stream, new SessionEvent(SessionEventKind.SourceComplete, track.Requests[held]), report);
                track.HeldSourceCompletes.Clear();
            }

            // As in squeezelite-R2 (slimproto.c:675-678), STMu reports the output running out: a track that another
            // follows ends with the start of the next one
            if (boundary is TimelineEvent.TrackEnded
                && trackId >= track.LastTrackId
                && !track.OutputEnded)
            {
                if (state == PlaybackState.Ended)
                {
                    track.OutputEnded = true;
                    this._pendingNotifications.Push(
                        stream, new SessionEvent(SessionEventKind.TrackEnded, track.Requests[trackId]), report);
                }
                else if (!track.PendingTrackEnds.Contains(trackId))
                {
                    this._pendingNotifications.ReserveTerminal();
                    track.PendingTrackEnds.Add(trackId);
                }
            }
        }
    }

    /// <summary>
    /// Ends what the closed session left on the player and waits for the receipt of the terminal epoch
    /// </summary>
    /// <param name="playerEvents">The messages of the player</param>
    /// <returns>A task that completes once the player has ended the epoch</returns>
    /// <exception cref="InvalidOperationException">The player refused the end, failed fatally or did not answer</exception>
    private async Task CleanupAsync(PlayerFeed playerEvents)
    {
        PlayerHandle handle = this._actor.Active.Handle;
        WireU64? pendingTerminal = this._pendingTerminal;
        try
        {
            if (this._current is CurrentTrack track)
            {
                this._current = null;
                WireU64 epoch = track.Epoch;
                await track.CancelAndJoinAsync();
                // The epoch is allocated before the source and the chain are ready: once the task has joined, the
                // player's next epoch tells whether Prepare was issued. An issued Prepare needs Stop and its receipt,
                // even before Prepared.
                if (pendingTerminal is null && handle.NextEpoch() > epoch.Value)
                    pendingTerminal = this._actor.SendTerminal(TrackTerminal.Stop, epoch);
            }

            if (pendingTerminal is null && this._report.Epoch is WireU64 last && handle.ReportingState(last) is not null)
            {
                handle.Stop(last);
                pendingTerminal = last;
            }
        }
        catch (PlayerHandleException error)
        {
            throw PlayerActor.HandleFailure(error);
        }

        if (pendingTerminal is not WireU64 terminal)
            return;

        using CancellationTokenSource timeout = new CancellationTokenSource(s_terminalReceipt);
        while (true)
        {
            ControlMessage message;
            try
            {
                message = await playerEvents.RecvAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!timeout.IsCancellationRequested)
                    throw;

                throw new InvalidOperationException("player terminal receipt timed out");
            }
            catch (PlayerHandleException error)
            {
                throw PlayerActor.HandleFailure(error);
            }

            switch (message)
            {
                case ControlMessage.Stopped stopped when stopped.Epoch == terminal:
                case ControlMessage.Flushed flushed when flushed.Epoch == terminal:
                    return;
                case ControlMessage.Error error:
                    if (error.Fatal)
                        throw new InvalidOperationException($"player fatal during source session cleanup: {error.Message}");
                    break;
            }
        }
    }

    /// <summary>
    /// Drops the waiting track, closing what was opened for it
    /// </summary>
    /// <param name="next">The waiting track, if any</param>
    /// <returns>A task that completes once what was opened is closed</returns>
    private static async Task CancelNextAsync(NextTrack? next)
    {
        switch (next)
        {
            case NextTrack.PreparingGroup preparing:
                await preparing.Preparation.CancelAsync();
                break;
            case NextTrack.Ready ready:
                if (ready.Opened is OpenedSource opened)
                    await opened.ShutdownAsync();
                break;
        }
    }

    /// <summary>
    /// The output buffer size and fullness to report to the music server, in bytes of 8 bits per frame: the player
    /// credit not yet consumed, and the units it holds. The credit of Opus is in compressed bytes, which say nothing of
    /// the frames they decode to: both figures are the frames the player holds.
    /// </summary>
    /// <param name="format">The format of the playing epoch</param>
    /// <param name="bufferedUnits">The units the player holds</param>
    /// <param name="totalGranted">The bytes credited to the player</param>
    /// <param name="totalConsumed">The bytes the player consumed</param>
    /// <returns>The output buffer to report</returns>
    /// <exception cref="InvalidOperationException">The player's figures do not hold together</exception>
    private static OutputBuffer ProjectOutputBuffer(AudioFormat format, ulong bufferedUnits, ulong totalGranted, ulong totalConsumed)
    {
        if (totalGranted < totalConsumed)
            throw new InvalidOperationException("player credit is below consumed bytes");

        ulong capacityBytes = totalGranted - totalConsumed;
        ulong size;
        ulong full;
        if (format is AudioFormat.Dsd dsd)
        {
            size = capacityBytes / dsd.Channels * 8;
            ulong bytes = bufferedUnits / 8 + (bufferedUnits % 8 == 0 ? 0UL : 1UL);
            if (bytes > ulong.MaxValue / 8)
                throw new InvalidOperationException("DSD fullness overflow");

            full = bytes * 8;
        }
        else if (format is AudioFormat.Opus)
        {
            if (bufferedUnits > ulong.MaxValue / 8)
                throw new InvalidOperationException("Opus fullness overflow");

            full = bufferedUnits * 8;
            size = full;
        }
        else
        {
            if (format.DataLengthForUnits(1, out long frameBytes) is TypeError error)
                throw new InvalidOperationException(error.Describe());

            size = capacityBytes / (ulong)frameBytes * 8;
            if (bufferedUnits > ulong.MaxValue / 8)
                throw new InvalidOperationException("PCM fullness overflow");

            full = bufferedUnits * 8;
        }

        if (full > size)
            throw new InvalidOperationException("player reported output fullness above credited capacity");

        if (size > uint.MaxValue)
            throw new InvalidOperationException("output buffer size beyond 32 bits");

        return new OutputBuffer((uint)size, (uint)full);
    }

    /// <summary>
    /// The audible time in milliseconds of the current track at the instant <paramref name="now"/> of the player's
    /// clock, estimated from the last observation: see <see cref="PositionAt"/>
    /// </summary>
    /// <param name="track">The current track, if any</param>
    /// <param name="observed">The last observation, if any</param>
    /// <param name="now">The player's clock</param>
    /// <returns>The track time; <see langword="null"/> when it cannot be estimated</returns>
    private static uint? ElapsedAt(CurrentTrack? track, Live? observed, uint now)
    {
        if (PositionAt(track, observed, now) is not ulong position
            || track?.Stream?.Handle.Elapsed(track.Epoch, position) is not ElapsedUnits elapsed)
        {
            return null;
        }

        ulong milliseconds = elapsed.Units * 1000 / elapsed.Rate;
        return milliseconds > uint.MaxValue ? uint.MaxValue : (uint)milliseconds;
    }

    /// <summary>
    /// The output position the player plays at the instant <paramref name="now"/> of its clock, estimated from the last
    /// observation: it advances only while the output plays and never passes the end
    /// </summary>
    /// <param name="track">The current track, if any</param>
    /// <param name="observed">The last observation, if any</param>
    /// <param name="now">The player's clock</param>
    /// <returns>The position; <see langword="null"/> when it cannot be estimated</returns>
    private static ulong? PositionAt(CurrentTrack? track, Live? observed, uint now)
    {
        if (observed is not Live live || track is null || track.Epoch != live.Epoch)
            return null;

        uint since = unchecked(now - live.ObservedJiffies);
        // A clock estimate slightly behind the observation does not move backwards
        ulong running = live.Running && since < uint.MaxValue / 2 ? since : 0UL;
        ulong position = live.Position + running * live.RateHz / 1000;
        if (track.FinalPosition is WireU64 end)
            position = Math.Min(position, end.Value);
        return position;
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// The gains of the two channels of a volume, in Q16.16
    /// </summary>
    /// <param name="Left">The gain of the left channel</param>
    /// <param name="Right">The gain of the right channel</param>
    private readonly record struct Gains(int Left, int Right);

    /// <summary>
    /// The output buffer reported to the music server, in bytes of 8 bits per frame
    /// </summary>
    /// <param name="Size">The player credit not yet consumed</param>
    /// <param name="Fullness">The units the player holds</param>
    private readonly record struct OutputBuffer(uint Size, uint Fullness);

    /// <summary>
    /// The inputs the loop may take in one turn
    /// </summary>
    /// <param name="Track">The events of the track tasks, which may queue two reports</param>
    /// <param name="Player">The messages of the player, which may queue one report</param>
    /// <param name="Reserve">The room for the first queued report</param>
    /// <param name="Observe">The pending observation of the player, once every report is out</param>
    /// <param name="Settle">The observed end of the epoch, once its boundaries are out</param>
    /// <param name="Stop">The terminal fence, once every report is out</param>
    /// <param name="Tick">The periodic status during playback</param>
    private sealed record InputGates(bool Track, bool Player, bool Reserve, bool Observe, bool Settle, bool Stop, bool Tick);

    /// <summary>
    /// The waits of the session loop, one per input at most, armed again only once what it brought is taken: an input
    /// that is not read holds back what it would bring
    /// </summary>
    private sealed class SessionWaits : IDisposable
    {
        #region Static fields

        /// <summary>
        /// Interval of the unsolicited <c>STMt</c> during playback, as in squeezelite
        /// </summary>
        private static readonly long s_statusInterval = Stopwatch.Frequency;

        /// <summary>
        /// How late a status tick may fire and still keep its schedule: a later one restarts the schedule from its own
        /// instant
        /// </summary>
        private static readonly long s_tickTolerance = Stopwatch.Frequency / 200;

        #endregion

        #region Fields

        /// <summary>
        /// Ends every wait
        /// </summary>
        private readonly CancellationTokenSource _waits;

        /// <summary>
        /// Wakes the loop
        /// </summary>
        private readonly Action _woken;

        /// <summary>
        /// The timer of the close of the stream, while armed
        /// </summary>
        private FinishTimer? _finish;

        /// <summary>
        /// The timer of the next status tick, while armed
        /// </summary>
        private Task? _tick;

        /// <summary>
        /// When the next status tick is due, as a <see cref="Stopwatch"/> timestamp
        /// </summary>
        private long _tickDue;

        #endregion

        #region Constructor

        /// <summary>
        /// The waits of a session ended by <paramref name="cancel"/>, which wake the loop through
        /// <paramref name="woken"/>
        /// </summary>
        /// <param name="cancel">Ends the actor</param>
        /// <param name="woken">Wakes the loop</param>
        /// <param name="failureSeen">The version of the failure of the reports already seen</param>
        /// <param name="volumeSeen">The version of the failure of the music server volume already seen</param>
        /// <param name="lifecycleSeen">The version of the registry lifecycle already seen</param>
        public SessionWaits(CancellationToken cancel, Action woken, ulong failureSeen, ulong volumeSeen, ulong lifecycleSeen)
        {
            this._waits = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            this._woken = woken;
            this._tickDue = Stopwatch.GetTimestamp();
            this.FailureSeen = failureSeen;
            this.VolumeSeen = volumeSeen;
            this.LifecycleSeen = lifecycleSeen;
        }

        #endregion

        #region Public methods

        /// <summary>
        /// Has <paramref name="task"/> wake the loop when it ends
        /// </summary>
        /// <typeparam name="T">The type of the task</typeparam>
        /// <param name="task">The wait</param>
        /// <returns>The wait</returns>
        public T Arm<T>(T task)
            where T : Task
        {
            task.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(this._woken);
            return task;
        }

        /// <summary>
        /// Arms the timer of the close of the stream for <paramref name="at"/>, unless it is armed for an earlier or
        /// the same instant: a later end is armed when the timer fires
        /// </summary>
        /// <param name="at">When the stream closes, as a <see cref="Stopwatch"/> timestamp</param>
        public void ArmFinish(long at)
        {
            if (this._finish is not null && at >= this._finish.At)
                return;

            if (this._finish is not null)
            {
                this._finish.Cancel.Cancel();
                this._finish.Cancel.Dispose();
            }

            CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(this._waits.Token);
            Task delay = Task.Delay(Stopwatch.GetElapsedTime(Math.Min(Stopwatch.GetTimestamp(), at), at), cancel.Token);
            this._finish = new FinishTimer(this.Arm(delay), at, cancel);
        }

        /// <summary>
        /// Takes the timer of the close of the stream once it has fired
        /// </summary>
        /// <returns>The instant the timer was armed for; <see langword="null"/> while it is not armed or has not fired</returns>
        public long? TakeFiredFinish()
        {
            if (this._finish is null || !this._finish.Task.IsCompleted)
                return null;

            FinishTimer fired = this._finish;
            this._finish = null;
            fired.Cancel.Dispose();
            return fired.At;
        }

        /// <summary>
        /// Arms the timer of the next status tick, unless it is armed
        /// </summary>
        public void ArmTick()
        {
            this._tick ??= this.Arm(Task.Delay(Stopwatch.GetElapsedTime(Math.Min(Stopwatch.GetTimestamp(), this._tickDue), this._tickDue), this._waits.Token));
        }

        /// <summary>
        /// Takes the status tick once it has fired, and schedules the next one: a late tick fires once and the schedule
        /// keeps its phase
        /// </summary>
        /// <returns>Whether the tick had fired</returns>
        public bool TakeFiredTick()
        {
            if (this._tick is null || !this._tick.IsCompleted)
                return false;

            this._tick = null;
            long now = Stopwatch.GetTimestamp();
            long late = now - this._tickDue;
            this._tickDue = late > s_tickTolerance ? now + s_statusInterval - late % s_statusInterval : this._tickDue + s_statusInterval;
            return true;
        }

        /// <summary>
        /// Ends every wait and waits for those that may still run
        /// </summary>
        /// <returns>A task that completes once the waits have ended</returns>
        public async Task EndAsync()
        {
            await this._waits.CancelAsync();
            Task?[] outstanding = new Task?[] { this.Command, this.Track, this.Reserve, this._finish?.Task, this._tick };
            foreach (Task? wait in outstanding)
            {
                if (wait is not null)
                    await wait.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            this._finish?.Cancel.Dispose();
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            this._waits.Dispose();
        }

        #endregion

        #region Properties

        /// <summary>
        /// Ends every wait
        /// </summary>
        public CancellationToken Token => this._waits.Token;

        /// <summary>
        /// The next command of the source
        /// </summary>
        public Task<SessionCommand?>? Command { get; set; }

        /// <summary>
        /// An event of the track tasks to read; <see langword="false"/> once the channel is closed
        /// </summary>
        public Task<bool>? Track { get; set; }

        /// <summary>
        /// The room for the first queued report
        /// </summary>
        public Task? Reserve { get; set; }

        /// <summary>
        /// A change of the failure of the reports
        /// </summary>
        public Task? FailureChanged { get; set; }

        /// <summary>
        /// A change of the failure of the music server volume
        /// </summary>
        public Task? VolumeChanged { get; set; }

        /// <summary>
        /// A change of the registry lifecycle
        /// </summary>
        public Task? LifecycleChanged { get; set; }

        /// <summary>
        /// The version of the failure of the reports already seen
        /// </summary>
        public ulong FailureSeen { get; set; }

        /// <summary>
        /// The version of the failure of the music server volume already seen
        /// </summary>
        public ulong VolumeSeen { get; set; }

        /// <summary>
        /// The version of the registry lifecycle already seen
        /// </summary>
        public ulong LifecycleSeen { get; set; }

        #endregion

        #region Nested classes

        /// <summary>
        /// An armed timer of the close of the stream
        /// </summary>
        /// <param name="Task">The timer</param>
        /// <param name="At">The instant it is armed for, as a <see cref="Stopwatch"/> timestamp</param>
        /// <param name="Cancel">Stops the timer</param>
        private sealed record FinishTimer(Task Task, long At, CancellationTokenSource Cancel);

        #endregion
    }

    #endregion
}
