// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;
using LuxHPA.Protocol.Framing;
using LuxHPA.Protocol.Messages;
using System.Buffers;
using System.Threading.Channels;

namespace LuxDsp.Engine.Players;

/// <summary>
/// Why a <see cref="PlayerHandle"/> operation failed
/// </summary>
internal enum HandleError
{
    /// <summary>
    /// The player's connections are gone
    /// </summary>
    Disconnected,

    /// <summary>
    /// The track the operation belonged to was cancelled
    /// </summary>
    Cancelled,

    /// <summary>
    /// The subscription fell behind the player's messages and lost some
    /// </summary>
    EventLagged,

    /// <summary>
    /// The bounded queue towards the player is full
    /// </summary>
    QueueFull,

    /// <summary>
    /// The message belongs to another session
    /// </summary>
    WrongSession,

    /// <summary>
    /// The epoch is not the current one
    /// </summary>
    StaleEpoch,

    /// <summary>
    /// The command is not outstanding
    /// </summary>
    StaleCommand,

    /// <summary>
    /// The audio block does not follow the previous one
    /// </summary>
    WrongSequence,

    /// <summary>
    /// The audio block does not start where the previous one ended
    /// </summary>
    WrongPosition,

    /// <summary>
    /// The format is not the prepared one, or the player does not declare it
    /// </summary>
    InvalidFormat,

    /// <summary>
    /// The audio data does not fit the format or the player's payload limit
    /// </summary>
    InvalidPayload,

    /// <summary>
    /// The player has not granted the credit the audio needs
    /// </summary>
    NoCredit,

    /// <summary>
    /// The operation does not fit the state of the epoch
    /// </summary>
    InvalidState,

    /// <summary>
    /// A counter would overflow
    /// </summary>
    Overflow,

    /// <summary>
    /// The player could not prepare the epoch
    /// </summary>
    PrepareFailed,

    /// <summary>
    /// The player reported a fatal error in the epoch
    /// </summary>
    RemoteError,
}

/// <summary>
/// A failed <see cref="PlayerHandle"/> operation
/// </summary>
internal sealed class PlayerHandleException : Exception
{
    #region Constructor

    /// <summary>
    /// A failure of kind <paramref name="error"/> described by <paramref name="message"/>
    /// </summary>
    /// <param name="error">What failed</param>
    /// <param name="message">The description</param>
    private PlayerHandleException(HandleError error, string message)
        : base(message)
    {
        this.Error = error;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// A failure without details
    /// </summary>
    /// <param name="error">What failed</param>
    /// <returns>The exception</returns>
    public static PlayerHandleException Of(HandleError error) => new PlayerHandleException(error, error.ToString());

    /// <summary>
    /// The subscription lost <paramref name="count"/> messages
    /// </summary>
    /// <param name="count">The messages lost</param>
    /// <returns>The exception</returns>
    public static PlayerHandleException EventLagged(ulong count) =>
        new PlayerHandleException(HandleError.EventLagged, $"EventLagged count={count}");

    /// <summary>
    /// The player answered <c>PrepareFailed</c>
    /// </summary>
    /// <param name="code">The code of the failure</param>
    /// <param name="message">The reason the player gave</param>
    /// <returns>The exception</returns>
    public static PlayerHandleException PrepareFailed(ErrorCode code, string message) =>
        new PlayerHandleException(HandleError.PrepareFailed, $"PrepareFailed code={code} message={message}");

    /// <summary>
    /// The player reported a fatal <c>Error</c>
    /// </summary>
    /// <param name="code">The code of the error</param>
    /// <param name="message">The reason the player gave</param>
    /// <returns>The exception</returns>
    public static PlayerHandleException RemoteError(ErrorCode code, string message) =>
        new PlayerHandleException(HandleError.RemoteError, $"RemoteError code={code} message={message}");

    #endregion

    #region Properties

    /// <summary>
    /// What failed
    /// </summary>
    public HandleError Error { get; }

    #endregion
}

/// <summary>
/// A block of audio for <see cref="PlayerHandle.SendAudioAsync"/>
/// </summary>
/// <param name="Epoch">The epoch it belongs to</param>
/// <param name="Sequence">Its place among the blocks of the epoch</param>
/// <param name="Position">The unit of the epoch it starts at</param>
/// <param name="Units">The units it holds</param>
/// <param name="Data">
/// The audio, rented from <see cref="System.Buffers.ArrayPool{T}.Shared"/>: the send takes it over and returns it
/// </param>
/// <param name="Length">The bytes of <paramref name="Data"/> that hold the audio</param>
internal readonly record struct AudioBlock(WireU64 Epoch, WireU64 Sequence, WireU64 Position, uint Units, byte[] Data, int Length);

/// <summary>
/// A level a player took on its device that the source does not hold yet, as the gains of the source for its neutral
/// volume
/// </summary>
/// <param name="Left">The left gain in Q16.16</param>
/// <param name="Right">The right gain in Q16.16</param>
/// <param name="NeutralVolume">
/// The neutral volume the player reported in this connection; <see langword="null"/> for gains kept from an earlier
/// connection, which may be above the level the device holds now
/// </param>
internal readonly record struct PendingVolume(int Left, int Right, int? NeutralVolume);

/// <summary>
/// Which terminal command ends an epoch
/// </summary>
internal enum TerminalKind
{
    /// <summary>
    /// <c>Flush</c>, confirmed by <c>Flushed</c>
    /// </summary>
    Flush,

    /// <summary>
    /// <c>Stop</c>, confirmed by <c>Stopped</c>
    /// </summary>
    Stop,
}

/// <summary>
/// The outbound state of the current epoch
/// </summary>
internal sealed class EpochState
{
    /// <summary>
    /// The epoch
    /// </summary>
    public required ulong Epoch { get; init; }

    /// <summary>
    /// The format of its <c>Prepare</c>
    /// </summary>
    public required AudioFormat Format { get; init; }

    /// <summary>
    /// The latency of its <c>Prepare</c>
    /// </summary>
    public required ulong LatencyUnits { get; init; }

    /// <summary>
    /// Its <c>Prepare</c>, sent again to a resumed player that does not have the epoch
    /// </summary>
    public required ControlMessage.Prepare Prepare { get; init; }

    /// <summary>
    /// Whether the epoch plays: null before its <c>Start</c>, then as the last <c>Pause</c>, <c>Resume</c> or
    /// <c>ResumeAt</c> left it
    /// </summary>
    public bool? Running { get; set; }

    /// <summary>
    /// The last <c>Volume</c> of the epoch
    /// </summary>
    public ControlMessage.Volume? Volume { get; set; }

    /// <summary>
    /// The resumed player sends its <c>Prepared</c> of the epoch again
    /// </summary>
    public bool PreparedRestated { get; set; }

    /// <summary>
    /// The player answered <c>Prepared</c>
    /// </summary>
    public bool Prepared { get; set; }

    /// <summary>
    /// The sequence of the next audio block
    /// </summary>
    public ulong NextSequence { get; set; }

    /// <summary>
    /// The position of the next audio block
    /// </summary>
    public required ulong NextPosition { get; set; }

    /// <summary>
    /// The bytes the player has granted
    /// </summary>
    public ulong TotalGranted { get; set; }

    /// <summary>
    /// The bytes of audio queued
    /// </summary>
    public ulong TotalSent { get; set; }

    /// <summary>
    /// <c>EndOfStream</c> was sent
    /// </summary>
    public bool Ended { get; set; }

    /// <summary>
    /// The last block of the epoch was sent: an Opus block that declares fewer units than its packets decode to
    /// </summary>
    public bool LastSent { get; set; }
}

/// <summary>
/// A command sent with a command id, until its final <c>ControlResult</c>
/// </summary>
/// <param name="Epoch">The epoch it was sent in</param>
/// <param name="CommandId">Its id</param>
/// <param name="Kind">What the command is</param>
/// <param name="Applied">The player reported it applied</param>
internal sealed record OutstandingControl(ulong Epoch, ulong CommandId, FiniteKind Kind, bool Applied);

/// <summary>
/// A message kept by <see cref="RecentMessages"/>, with its arrival number
/// </summary>
/// <param name="Sequence">The arrival number</param>
/// <param name="Message">The message</param>
internal sealed record RecentMessage(ulong Sequence, ControlMessage Message);

/// <summary>
/// A <c>Flush</c> or <c>Stop</c> sent and not yet confirmed
/// </summary>
/// <param name="Epoch">The epoch it ends</param>
/// <param name="Kind">The terminal command</param>
internal sealed record PendingTerminal(ulong Epoch, TerminalKind Kind);

/// <summary>
/// The change to the flow a validated command makes once sent
/// </summary>
internal abstract record FlowAction
{
    /// <summary>
    /// No change
    /// </summary>
    public sealed record None : FlowAction
    {
        /// <summary>
        /// The single instance
        /// </summary>
        public static None Instance { get; } = new None();
    }

    /// <summary>
    /// Opens the epoch
    /// </summary>
    /// <param name="State">The new epoch</param>
    public sealed record Prepare(EpochState State) : FlowAction;

    /// <summary>
    /// Ends the epoch and waits for the player's <c>Flushed</c> or <c>Stopped</c>
    /// </summary>
    /// <param name="Epoch">The epoch ended</param>
    /// <param name="Kind">The terminal command</param>
    public sealed record Invalidate(ulong Epoch, TerminalKind Kind) : FlowAction;

    /// <summary>
    /// Marks the end of the epoch's audio
    /// </summary>
    public sealed record End : FlowAction;

    /// <summary>
    /// Records an outstanding command
    /// </summary>
    /// <param name="Outstanding">The command</param>
    public sealed record Control(OutstandingControl Outstanding) : FlowAction;

    /// <summary>
    /// Records whether the epoch plays
    /// </summary>
    /// <param name="Running">The epoch plays</param>
    public sealed record Transport(bool Running) : FlowAction;

    /// <summary>
    /// Records the volume of the epoch
    /// </summary>
    /// <param name="Message">The volume</param>
    public sealed record Volume(ControlMessage.Volume Message) : FlowAction;

    /// <summary>
    /// Records whether the levels of the player go back to the music server
    /// </summary>
    /// <param name="Message">What the player is told</param>
    public sealed record VolumeReturn(ControlMessage.MusicServerVolume Message) : FlowAction;
}

/// <summary>
/// A command sent with a command id
/// </summary>
internal enum FiniteKind
{
    /// <summary>
    /// <c>PauseFor</c>
    /// </summary>
    PauseFor,

    /// <summary>
    /// <c>Skip</c>
    /// </summary>
    Skip,

    /// <summary>
    /// <c>ResumeAt</c>
    /// </summary>
    ResumeAt,
}

/// <summary>
/// The latest messages of each kind that change what the playback waits for, in arrival order: what a subscriber
/// that lagged needs to catch up
/// </summary>
internal sealed class RecentMessages
{
    #region Fields

    /// <summary>
    /// The last control results and terminal receipts, as many as the control queue holds
    /// </summary>
    private readonly Queue<RecentMessage> _receipts = new Queue<RecentMessage>(SendFlow.ControlQueue);

    /// <summary>
    /// The arrival number of the last message recorded
    /// </summary>
    private ulong _sequence;

    /// <summary>
    /// The last playback status
    /// </summary>
    private RecentMessage? _status;

    #endregion

    #region Public methods

    /// <summary>
    /// Records <paramref name="message"/> if it is of a kind kept
    /// </summary>
    /// <param name="message">A message the flow has applied</param>
    public void Record(ControlMessage message)
    {
        this._sequence++;
        switch (message)
        {
            case ControlMessage.PlaybackStatus:
                this._status = new RecentMessage(this._sequence, message);
                break;
            case ControlMessage.DeviceVolumeChanged:
                this.DeviceVolume = new RecentMessage(this._sequence, message);
                break;
            case ControlMessage.Flushed:
            case ControlMessage.Stopped:
            case ControlMessage.ControlResult:
                if (this._receipts.Count == SendFlow.ControlQueue)
                    this._receipts.Dequeue();
                this._receipts.Enqueue(new RecentMessage(this._sequence, message));
                break;
        }
    }

    /// <summary>
    /// The kept messages in arrival order
    /// </summary>
    /// <returns>The kept messages, in arrival order</returns>
    public List<ControlMessage> Snapshot()
    {
        List<RecentMessage> recent = new List<RecentMessage>(this._receipts.Count + 2);
        if (this._status is not null)
            recent.Add(this._status);
        if (this.DeviceVolume is not null)
            recent.Add(this.DeviceVolume);
        recent.AddRange(this._receipts);
        recent.Sort((left, right) => left.Sequence.CompareTo(right.Sequence));
        return recent.ConvertAll(entry => entry.Message);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The last device volume, until the source holds it
    /// </summary>
    public RecentMessage? DeviceVolume { get; set; }

    #endregion
}

/// <summary>
/// The outbound flow of a session: the epoch the player is in, its credit and the commands awaiting a result. Every
/// member runs under the lock of the instance.
/// </summary>
internal sealed class SendFlow
{
    #region Constants

    /// <summary>
    /// Control messages queued towards a player, and commands outstanding at once
    /// </summary>
    public const int ControlQueue = 64;

    #endregion

    #region Fields

    /// <summary>
    /// The session of the flow
    /// </summary>
    private readonly SessionId _session;

    /// <summary>
    /// The blocks of the current epoch the player may not have consumed
    /// </summary>
    private readonly RetainedAudio _retained = new RetainedAudio();

    /// <summary>
    /// The commands awaiting their final <c>ControlResult</c>, by command id
    /// </summary>
    private readonly Dictionary<ulong, OutstandingControl> _outstandingControls = [];

    /// <summary>
    /// A Flush or Stop sent and not yet confirmed
    /// </summary>
    private PendingTerminal? _pendingTerminal;

    /// <summary>
    /// The last <c>MusicServerVolume</c> of the session
    /// </summary>
    private ControlMessage.MusicServerVolume? _volumeReturn;

    /// <summary>
    /// The id of the last command sent with a command id
    /// </summary>
    private ulong _lastCommandId;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts the flow of <paramref name="session"/> with no epoch
    /// </summary>
    /// <param name="session">The session of the flow</param>
    /// <param name="capabilities">The formats the player accepts</param>
    /// <param name="clock">The model of the player's clock</param>
    public SendFlow(SessionId session, Capabilities capabilities, PlayerClock clock)
    {
        this._session = session;
        this.Capabilities = capabilities;
        this.Clock = clock;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The id of the next command of <paramref name="epoch"/> acknowledged with <c>ControlResult</c>
    /// </summary>
    /// <param name="epoch">The epoch of the command</param>
    /// <param name="commandId">The id of the command</param>
    /// <returns>Why the command cannot be sent</returns>
    public HandleError? NextCommandId(WireU64 epoch, out WireU64 commandId)
    {
        commandId = default;
        EpochState? state = this.CurrentEpoch(epoch);
        if (state is null)
            return HandleError.StaleEpoch;
        if (!state.Prepared)
            return HandleError.InvalidState;
        if (this._outstandingControls.Count >= ControlQueue)
            return HandleError.QueueFull;
        if (this._lastCommandId == ulong.MaxValue)
            return HandleError.Overflow;
        commandId = this._lastCommandId + 1;
        return null;
    }

    /// <summary>
    /// Applies a <c>ControlResult</c> to its outstanding command
    /// </summary>
    /// <param name="epoch">The epoch of the command</param>
    /// <param name="commandId">The id of the command</param>
    /// <param name="phase">What the player did with it</param>
    /// <returns>Why the result does not apply</returns>
    public HandleError? AcceptControlResult(WireU64 epoch, WireU64 commandId, ControlPhase phase)
    {
        if (!this.AcceptsAnyEpoch(epoch))
            return HandleError.StaleEpoch;
        if (!this._outstandingControls.TryGetValue(commandId.Value, out OutstandingControl? control) || control.Epoch != epoch.Value)
            return HandleError.StaleCommand;
        switch (phase)
        {
            case ControlPhase.Applied when !control.Applied:
                this._outstandingControls[commandId.Value] = control with { Applied = true };
                return null;
            case ControlPhase.Completed when control.Applied:
            // A command waiting for its turn, or for its output, ends superseded without having been applied
            case ControlPhase.Superseded:
            case ControlPhase.Rejected when !control.Applied:
                this._outstandingControls.Remove(commandId.Value);
                return null;
            default:
                return HandleError.InvalidState;
        }
    }

    /// <summary>
    /// Whether queued audio of <paramref name="epoch"/> may still be written
    /// </summary>
    /// <param name="epoch">The epoch of the audio</param>
    /// <returns>Whether the epoch is the current one and it is prepared</returns>
    public bool AcceptsQueuedEpoch(WireU64 epoch) => this.Epoch is not null && this.Epoch.Prepared && this.Epoch.Epoch == epoch.Value;

    /// <summary>
    /// Whether a status of <paramref name="epoch"/> applies: it is the current epoch
    /// </summary>
    /// <param name="epoch">The epoch of the status</param>
    /// <returns>Whether the epoch is the current one</returns>
    public bool AcceptsStatusEpoch(WireU64 epoch) => this.Epoch is not null && this.Epoch.Epoch == epoch.Value;

    /// <summary>
    /// Whether <paramref name="epoch"/> is the current epoch, or the one a Flush or Stop is ending
    /// </summary>
    /// <param name="epoch">The epoch of the message</param>
    /// <returns>Whether the epoch is the current one or the one of the pending Flush or Stop</returns>
    public bool AcceptsAnyEpoch(WireU64 epoch) =>
        this.AcceptsStatusEpoch(epoch) || (this._pendingTerminal is not null && this._pendingTerminal.Epoch == epoch.Value);

    /// <summary>
    /// Completes the pending terminal command if it is <paramref name="kind"/> of <paramref name="epoch"/>
    /// </summary>
    /// <param name="epoch">The epoch the receipt names</param>
    /// <param name="kind">The terminal command the receipt confirms</param>
    /// <returns>Whether the receipt completed the pending command</returns>
    public bool CompleteTerminal(ulong epoch, TerminalKind kind)
    {
        if (this._pendingTerminal != new PendingTerminal(epoch, kind))
            return false;
        this._pendingTerminal = null;
        foreach (KeyValuePair<ulong, OutstandingControl> outstanding in this._outstandingControls)
        {
            if (outstanding.Value.Epoch == epoch)
                this._outstandingControls.Remove(outstanding.Key);
        }
        return true;
    }

    /// <summary>
    /// Applies <c>Prepared</c>: once, in the format and latency of the <c>Prepare</c>, still declared
    /// </summary>
    /// <param name="epoch">The epoch prepared</param>
    /// <param name="format">The format the player prepared</param>
    /// <param name="latencyUnits">The latency the player prepared</param>
    /// <returns>Why the receipt does not apply</returns>
    public HandleError? AcceptPrepared(WireU64 epoch, AudioFormat format, WireU64 latencyUnits)
    {
        bool supported = this.Declares(format);
        EpochState? state = this.CurrentEpoch(epoch);
        if (state is null)
            return HandleError.StaleEpoch;
        if (state.Format != format || state.LatencyUnits != latencyUnits.Value || !supported)
            return HandleError.InvalidFormat;
        if (state.Prepared)
        {
            if (!state.PreparedRestated)
                return HandleError.InvalidState;
            // The resumed player tells again what it already told
            state.PreparedRestated = false;
            return HandleError.StaleEpoch;
        }
        state.Prepared = true;
        return null;
    }

    /// <summary>
    /// Applies <c>PrepareFailed</c>: the epoch is released, its number stays used
    /// </summary>
    /// <param name="epoch">The epoch that failed</param>
    /// <returns>Why the receipt does not apply</returns>
    public HandleError? FailPrepare(WireU64 epoch)
    {
        EpochState? state = this.CurrentEpoch(epoch);
        if (state is null)
            return HandleError.StaleEpoch;
        if (state.Prepared)
            return HandleError.InvalidState;
        this.Epoch = null;
        return null;
    }

    /// <summary>
    /// Applies <c>Credit</c>: the total granted never goes back, nor below what was sent
    /// </summary>
    /// <param name="epoch">The epoch of the credit</param>
    /// <param name="total">The bytes granted since the start of the epoch</param>
    /// <returns>Why the credit does not apply</returns>
    public HandleError? GrantCredit(WireU64 epoch, WireU64 total)
    {
        EpochState? state = this.CurrentEpoch(epoch);
        if (state is null)
            return HandleError.StaleEpoch;
        if (!state.Prepared)
            return HandleError.InvalidState;
        if (total.Value < state.TotalGranted || total.Value < state.TotalSent)
            return HandleError.NoCredit;
        this.TakeCredit(state, total);
        return null;
    }

    /// <summary>
    /// Whether the player has granted credit up to <paramref name="requiredTotal"/>
    /// </summary>
    /// <param name="epoch">The epoch of the audio</param>
    /// <param name="requiredTotal">The bytes the audio needs granted since the start of the epoch</param>
    /// <param name="granted">The player has granted them</param>
    /// <returns>Why the credit cannot be checked</returns>
    public HandleError? HasCredit(WireU64 epoch, WireU64 requiredTotal, out bool granted)
    {
        granted = false;
        EpochState? state = this.CurrentEpoch(epoch);
        if (state is null)
            return HandleError.StaleEpoch;
        if (!state.Prepared)
            return HandleError.InvalidState;
        granted = state.TotalGranted >= requiredTotal.Value;
        return null;
    }

    /// <summary>
    /// Checks a command against the flow and returns the change it makes once sent
    /// </summary>
    /// <param name="session">The session the command is sent on</param>
    /// <param name="message">The command</param>
    /// <param name="action">The change the command makes once sent</param>
    /// <returns>Why the command cannot be sent</returns>
    public HandleError? ValidateCommand(SessionId session, ControlMessage message, out FlowAction action)
    {
        action = FlowAction.None.Instance;
        if (session != this._session || PlayerMessages.SessionOf(message) != this._session)
            return HandleError.WrongSession;
        EpochState? state;
        switch (message)
        {
            case ControlMessage.Prepare prepare:
                if (!this.Declares(prepare.Format))
                    return HandleError.InvalidFormat;
                if (prepare.Epoch.Value <= this.LastEpoch)
                    return HandleError.StaleEpoch;
                if (this._pendingTerminal is not null || this.Epoch is not null)
                    return HandleError.InvalidState;
                action = new FlowAction.Prepare(new EpochState
                {
                    Epoch = prepare.Epoch.Value,
                    Format = prepare.Format,
                    LatencyUnits = prepare.LatencyUnits.Value,
                    NextPosition = prepare.StartPosition.Value,
                    Prepare = prepare,
                });
                return null;
            case ControlMessage.EndOfStream end:
                state = this.CurrentEpoch(end.Epoch);
                if (state is null)
                    return HandleError.StaleEpoch;
                if (!state.Prepared || state.Ended || state.NextSequence != end.NextSequence.Value || state.NextPosition != end.EndPosition.Value)
                    return HandleError.InvalidState;
                action = new FlowAction.End();
                return null;
            case ControlMessage.Flush flush:
                if (this.CurrentEpoch(flush.Epoch) is null)
                    return HandleError.StaleEpoch;
                action = new FlowAction.Invalidate(flush.Epoch.Value, TerminalKind.Flush);
                return null;
            case ControlMessage.Stop stop:
                if (this.CurrentEpoch(stop.Epoch) is null)
                    return HandleError.StaleEpoch;
                action = new FlowAction.Invalidate(stop.Epoch.Value, TerminalKind.Stop);
                return null;
            case ControlMessage.Start:
            case ControlMessage.Pause:
            case ControlMessage.Resume:
            case ControlMessage.Volume:
                WireU64 commandEpoch = message switch
                {
                    ControlMessage.Start start => start.Epoch,
                    ControlMessage.Pause pause => pause.Epoch,
                    ControlMessage.Resume resume => resume.Epoch,
                    _ => ((ControlMessage.Volume)message).Epoch,
                };
                state = this.CurrentEpoch(commandEpoch);
                if (state is null)
                    return HandleError.StaleEpoch;
                if (!state.Prepared)
                    return HandleError.InvalidState;
                action = message switch
                {
                    ControlMessage.Pause => new FlowAction.Transport(false),
                    ControlMessage.Volume volume => new FlowAction.Volume(volume),
                    _ => new FlowAction.Transport(true),
                };
                return null;
            // NextCommandId checked the epoch and gave the id
            case ControlMessage.PauseFor pauseFor:
                action = Finite(pauseFor.Epoch, pauseFor.CommandId, FiniteKind.PauseFor);
                return null;
            case ControlMessage.Skip skip:
                action = Finite(skip.Epoch, skip.CommandId, FiniteKind.Skip);
                return null;
            case ControlMessage.ResumeAt resumeAt:
                action = Finite(resumeAt.Epoch, resumeAt.CommandId, FiniteKind.ResumeAt);
                return null;
            case ControlMessage.MusicServerVolume volumeReturn:
                action = new FlowAction.VolumeReturn(volumeReturn);
                return null;
            default:
                return HandleError.InvalidState;
        }
    }

    /// <summary>
    /// Applies the change of a command that has been queued
    /// </summary>
    /// <param name="action">The change validated with the command</param>
    public void Apply(FlowAction action)
    {
        switch (action)
        {
            case FlowAction.Prepare prepare:
                this.LastEpoch = prepare.State.Epoch;
                this.Epoch = prepare.State;
                this._pendingTerminal = null;
                break;
            case FlowAction.Invalidate invalidate:
                this.Epoch = null;
                this._pendingTerminal = new PendingTerminal(invalidate.Epoch, invalidate.Kind);
                break;
            case FlowAction.End:
                this.Epoch?.Ended = true;
                break;
            case FlowAction.Control control:
                this._lastCommandId = control.Outstanding.CommandId;
                this._outstandingControls[control.Outstanding.CommandId] = control.Outstanding;
                if (control.Outstanding.Kind == FiniteKind.ResumeAt)
                    this.Epoch?.Running = true;
                break;
            case FlowAction.Transport transport:
                this.Epoch?.Running = transport.Running;
                break;
            case FlowAction.Volume volume:
                this.Epoch?.Volume = volume.Message;
                break;
            case FlowAction.VolumeReturn volumeReturn:
                this._volumeReturn = volumeReturn.Message;
                break;
        }
    }

    /// <summary>
    /// Checks an audio block against the epoch and its credit, advances the epoch past it and returns its header
    /// </summary>
    /// <param name="block">The block</param>
    /// <param name="header">The header of the block</param>
    /// <returns>Why the block cannot be sent</returns>
    public HandleError? AcceptAudio(in AudioBlock block, out AudioHeader header)
    {
        header = default;
        EpochState? state = this.CurrentEpoch(block.Epoch);
        if (state is null)
            return HandleError.StaleEpoch;
        if (!state.Prepared)
            return HandleError.InvalidState;
        if (!this.Declares(state.Format))
            return HandleError.InvalidFormat;
        if (state.Ended || state.LastSent)
            return HandleError.InvalidState;
        if (block.Sequence.Value != state.NextSequence)
            return HandleError.WrongSequence;
        if (block.Position.Value != state.NextPosition)
            return HandleError.WrongPosition;
        if (block.Units == 0 || (ulong)block.Length > this.Capabilities.MaxAudioPayload || DecodedUnits(state.Format, block) is not uint decoded || decoded < block.Units)
            return HandleError.InvalidPayload;
        if (state.NextSequence == ulong.MaxValue
            || state.NextPosition > ulong.MaxValue - block.Units
            || state.TotalSent > ulong.MaxValue - (ulong)block.Length)
        {
            return HandleError.Overflow;
        }
        if (state.TotalSent + (ulong)block.Length > state.TotalGranted)
            return HandleError.NoCredit;
        header = new AudioHeader(this._session, block.Epoch, block.Sequence, block.Position, block.Units);
        this._retained.Keep(block);
        state.NextSequence++;
        state.NextPosition += block.Units;
        state.TotalSent += (ulong)block.Length;
        state.LastSent = decoded > block.Units;
        return null;
    }

    /// <summary>
    /// Whether the session can resume from what the player holds: the epoch it has open is the one of the flow, or the
    /// one the flow waits to close, or none while the flow has no epoch the player answered; its blocks and its credit
    /// are within what the flow sent and granted, and the flow keeps the blocks the player misses
    /// </summary>
    /// <param name="resume">What the player holds</param>
    /// <returns>Whether the session resumes</returns>
    public bool AcceptsResume(SessionResume resume)
    {
        if (this._pendingTerminal is PendingTerminal terminal)
            return resume.Epoch is null || resume.Epoch.Value.Value == terminal.Epoch;
        if (this.Epoch is not EpochState state)
            return resume.Epoch is null;
        if (resume.Epoch is null)
            return !state.Prepared;
        if (resume.Epoch.Value.Value != state.Epoch)
            return false;
        if (!state.Prepared)
            return resume.NextSequence.Value == 0;
        return resume.NextSequence.Value <= state.NextSequence
               && resume.TotalGrantedBytes.Value >= state.TotalGranted
               && (resume.NextSequence.Value == state.NextSequence
                   || this._retained.Holds(state.Epoch, resume.NextSequence.Value));
    }

    /// <summary>
    /// Sends a resumed player the state it may have missed, as <see cref="AcceptsResume"/> accepted it: whether its
    /// levels go back to the music server, then the <c>Stop</c> or <c>Flush</c> the flow waits on, the <c>Prepare</c>
    /// of an epoch the player does not have, or, in the epoch it has, the blocks it misses, then whether the epoch
    /// plays, its volume and its end
    /// </summary>
    /// <param name="resume">What the player holds</param>
    /// <param name="control">The control queue of the new connection</param>
    /// <param name="audio">The audio queue of the new connection</param>
    /// <returns>Whether the queues took it all</returns>
    public bool Restate(SessionResume resume, ChannelWriter<ControlMessage> control, AudioQueue audio)
    {
        if (this._volumeReturn is ControlMessage.MusicServerVolume volumeReturn && !control.TryWrite(volumeReturn))
            return false;
        if (this._pendingTerminal is PendingTerminal terminal)
        {
            return control.TryWrite(terminal.Kind == TerminalKind.Stop
                ? new ControlMessage.Stop { Session = this._session, Epoch = new WireU64(terminal.Epoch) }
                : new ControlMessage.Flush { Session = this._session, Epoch = new WireU64(terminal.Epoch) });
        }
        if (this.Epoch is not EpochState state)
            return true;
        if (!state.Prepared)
            return resume.Epoch is not null || control.TryWrite(state.Prepare);

        WireU64 epoch = new WireU64(state.Epoch);
        this.TakeCredit(state, resume.TotalGrantedBytes);
        state.PreparedRestated = true;
        if (resume.NextSequence.Value < state.NextSequence)
        {
            if (!audio.TryReserve())
                return false;
            audio.Write(AudioOutbound.Retained(new AudioHeader(this._session, epoch, resume.NextSequence, default, 0), state.NextSequence - resume.NextSequence.Value));
        }
        if (state.Running is bool running
            && !control.TryWrite(running
                ? new ControlMessage.Resume { Session = this._session, Epoch = epoch }
                : new ControlMessage.Pause { Session = this._session, Epoch = epoch }))
        {
            return false;
        }
        if (state.Volume is ControlMessage.Volume volume && !control.TryWrite(volume))
            return false;
        return !state.Ended || control.TryWrite(new ControlMessage.EndOfStream
        {
            Session = this._session, Epoch = epoch, NextSequence = new WireU64(state.NextSequence), EndPosition = new WireU64(state.NextPosition),
        });
    }

    /// <summary>
    /// Writes a block sent before the player resumed, when the epoch is still the current one
    /// </summary>
    /// <param name="epoch">The epoch of the block</param>
    /// <param name="sequence">The block</param>
    /// <param name="output">Where the frame goes</param>
    /// <returns>Whether the block was written</returns>
    public bool WriteRetained(WireU64 epoch, ulong sequence, IBufferWriter<byte> output)
    {
        if (!this.AcceptsQueuedEpoch(epoch) || !this._retained.Holds(epoch.Value, sequence))
            return false;
        this._retained.Write(this._session, sequence, output);
        return true;
    }

    /// <summary>
    /// Takes the commands awaiting their final <c>ControlResult</c>: a suspended session waits for none
    /// </summary>
    /// <returns>The commands</returns>
    public List<OutstandingControl> TakeOutstanding()
    {
        List<OutstandingControl> outstanding = [.. this._outstandingControls.Values];
        this._outstandingControls.Clear();
        return outstanding;
    }

    /// <summary>
    /// The current epoch if it is <paramref name="epoch"/>, otherwise <see langword="null"/>
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <returns>The current epoch; <see langword="null"/> when it is not <paramref name="epoch"/></returns>
    public EpochState? CurrentEpoch(WireU64 epoch)
    {
        if (this.Epoch is null || this.Epoch.Epoch != epoch.Value)
            return null;
        return this.Epoch;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The units the data of <paramref name="block"/> holds in <paramref name="format"/>: for PCM and DSD the block's
    /// own units when its length is theirs, for Opus the units its packets decode to
    /// </summary>
    /// <param name="format">The format of the epoch</param>
    /// <param name="block">The block</param>
    /// <returns>The units, or <see langword="null"/> when the data is not valid in <paramref name="format"/></returns>
    private static uint? DecodedUnits(AudioFormat format, in AudioBlock block)
    {
        if (format is AudioFormat.Opus)
            return AudioFormat.Opus.TryCountUnits(new ReadOnlySequence<byte>(block.Data, 0, block.Length), out uint units) ? units : null;
        return format.DataLengthForUnits(block.Units, out long expected) is null && expected == block.Length ? block.Units : null;
    }

    /// <summary>
    /// Records a command the player acknowledges with <c>ControlResult</c> as outstanding
    /// </summary>
    /// <param name="epoch">The epoch of the command</param>
    /// <param name="commandId">The id of the command</param>
    /// <param name="kind">What the command is</param>
    /// <returns>The change the command makes once sent</returns>
    private static FlowAction.Control Finite(WireU64 epoch, WireU64 commandId, FiniteKind kind) =>
        new FlowAction.Control(new OutstandingControl(epoch.Value, commandId.Value, kind, false));

    /// <summary>
    /// Takes the bytes the player granted since the start of the epoch; the first credit is its window, which the
    /// blocks kept for a resume follow
    /// </summary>
    /// <param name="state">The epoch of the credit</param>
    /// <param name="total">The bytes granted</param>
    private void TakeCredit(EpochState state, WireU64 total)
    {
        if (state.TotalGranted == 0 && total.Value > 0)
            this._retained.Open(state.Epoch, total.Value, this.Capabilities.MaxAudioPayload);
        state.TotalGranted = total.Value;
    }

    /// <summary>
    /// Whether the player declares <paramref name="format"/> now
    /// </summary>
    /// <param name="format">The format</param>
    /// <returns>Whether the capabilities of the player list the format</returns>
    private bool Declares(AudioFormat format)
    {
        ValueList<AudioFormat> formats = this.Capabilities.Formats;
        for (int index = 0; index < formats.Count; index++)
        {
            if (formats[index] == format)
                return true;
        }
        return false;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The lock every access to the flow takes
    /// </summary>
    public Lock Gate { get; } = new Lock();

    /// <summary>
    /// The formats the player accepts now
    /// </summary>
    public Capabilities Capabilities { get; set; }

    /// <summary>
    /// The last epoch prepared
    /// </summary>
    public ulong LastEpoch { get; private set; }

    /// <summary>
    /// The current epoch
    /// </summary>
    public EpochState? Epoch { get; private set; }

    /// <summary>
    /// The player lost its connections and has not resumed: commands change the flow and are not sent
    /// </summary>
    public bool Suspended { get; set; }

    /// <summary>
    /// The model of the player's clock
    /// </summary>
    public PlayerClock Clock { get; }

    /// <summary>
    /// What a subscriber that lagged needs to catch up
    /// </summary>
    public RecentMessages Recent { get; } = new RecentMessages();

    /// <summary>
    /// The level the player last took on its device, until the source holds it
    /// </summary>
    public PendingVolume? PendingVolume { get; set; }

    /// <summary>
    /// The volume curve of the source the levels of the player go back to, which gives their gains;
    /// <see langword="null"/> while no music server is configured
    /// </summary>
    public required VolumeCurve? VolumeCurve { get; set; }

    /// <summary>
    /// Held while a change of <see cref="PendingVolume"/> is stored, so the stored gains change in the same order as
    /// the memory
    /// </summary>
    public SemaphoreSlim VolumeWrites { get; } = new SemaphoreSlim(1, 1);

    #endregion
}
