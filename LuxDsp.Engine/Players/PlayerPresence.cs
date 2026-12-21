// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.SignalPath;
using LuxHPA.Protocol.Messages;

namespace LuxDsp.Engine.Players;

/// <summary>
/// A connected player as the API shows it
/// </summary>
/// <param name="Id">The player id</param>
/// <param name="Name">
/// The name the player declares when it configures itself, the one LuxDSP gave it otherwise; <see langword="null"/>
/// until LuxDSP gives one
/// </param>
/// <param name="State">Who configures the player and where its configuration stands</param>
/// <param name="Reason">Why the player is <see cref="PlayerState.ToConfigure"/></param>
/// <param name="Profile">The id of the assigned profile</param>
/// <param name="Conversion">The saved conversion and what keeps it from playing</param>
/// <param name="Info">The player information of its <c>Hello</c>, or of its last <c>PlayerInfoChanged</c></param>
/// <param name="Addresses">Where its connections come from</param>
/// <param name="Capabilities">The formats the player accepts now; <see langword="null"/> until it declares them</param>
/// <param name="DsdCause">Why the player takes no DSD, when it takes none and the cause is known</param>
/// <param name="Output">The output the player opened for the playing epoch</param>
/// <param name="Playback">The last playback status</param>
/// <param name="Source">The connection to the player's music server</param>
/// <param name="ProfileRevision">The revision of the assigned profile, and the one the last track was prepared with</param>
/// <param name="SignalPath">The path of the playing epoch</param>
/// <param name="CapacityWait">The player waits for a free pipeline before it can play</param>
/// <param name="PlayerJiffies">The latest reading of the player's clock</param>
/// <param name="Suspended">The player lost its connections and its session waits for it to resume</param>
public sealed record PlayerPresence(
    string Id,
    string? Name,
    PlayerState State,
    StateReason? Reason,
    string? Profile,
    ConversionPresence Conversion,
    PlayerInfo Info,
    PlayerAddresses Addresses,
    Capabilities? Capabilities,
    DsdCause? DsdCause,
    OutputDevice? Output,
    PlaybackPresence? Playback,
    SourcePresence Source,
    ProfileRevisionPresence? ProfileRevision,
    SignalPathPresence? SignalPath,
    bool CapacityWait,
    uint PlayerJiffies,
    bool Suspended);

/// <summary>
/// Who configures a player and where its configuration stands
/// </summary>
public enum PlayerState
{
    /// <summary>
    /// The player configures itself
    /// </summary>
    SelfConfigured,

    /// <summary>
    /// LuxDSP configures the player, and it has no saved configuration yet
    /// </summary>
    ToActivate,

    /// <summary>
    /// The player received its configuration and has not answered it, or not declared its formats yet
    /// </summary>
    Applying,

    /// <summary>
    /// The player applied its configuration and declared its formats in the session
    /// </summary>
    Active,

    /// <summary>
    /// The device of the configuration is missing on the player, or the player rejected the configuration at the start
    /// of the session
    /// </summary>
    ToConfigure,
}

/// <summary>
/// Why a player is <see cref="PlayerState.ToConfigure"/>
/// </summary>
/// <param name="Kind">What happened</param>
/// <param name="Code">Why the player rejected the configuration, with <see cref="StateReasonKind.Rejected"/></param>
/// <param name="Message">The detail the player gave, with <see cref="StateReasonKind.Rejected"/></param>
public sealed record StateReason(StateReasonKind Kind, ConfigError? Code, string? Message);

/// <summary>
/// What keeps the configuration of a player from playing
/// </summary>
public enum StateReasonKind
{
    /// <summary>
    /// The device of the configuration is missing on the player
    /// </summary>
    DeviceNotFound,

    /// <summary>
    /// The player rejected the configuration
    /// </summary>
    Rejected,
}

/// <summary>
/// An active player and the envelope meter of the stream of its signal path
/// </summary>
/// <param name="Id">The player id</param>
/// <param name="Waveform">The meter; <see langword="null"/> without a stream</param>
/// <param name="Failed">The last track failed</param>
public sealed record MeteredPlayer(string Id, WaveformMeter? Waveform, bool Failed);

/// <summary>
/// The addresses the player's connections come from, as text
/// </summary>
/// <param name="Control">The address of the control connection</param>
/// <param name="Audio">The address of the audio connection; <see langword="null"/> until it is attached</param>
public sealed record PlayerAddresses(string Control, string? Audio);

/// <summary>
/// The last playback status of a player
/// </summary>
/// <param name="State">What the player is doing</param>
/// <param name="Position">The position in the epoch</param>
/// <param name="PositionQuality">How exact <paramref name="Position"/> is</param>
/// <param name="OutputFormat">The format of the playing epoch</param>
/// <param name="BufferedUnits">The audio the player holds</param>
/// <param name="BufferCapacityUnits">The audio the player's buffer holds when full, in the units of <paramref name="BufferedUnits"/></param>
/// <param name="Underruns">Times the player's output ran out of audio while playing, since it connected</param>
/// <param name="ErrorCode">Where the track failed; the client builds its text from it</param>
/// <param name="Issues">Why the conversion refused the track</param>
public sealed record PlaybackPresence(
    PlaybackState State,
    WireU64 Position,
    PositionQuality PositionQuality,
    AudioFormat? OutputFormat,
    WireU64 BufferedUnits,
    WireU64? BufferCapacityUnits,
    ulong Underruns,
    TrackFailure? ErrorCode,
    List<Issue> Issues);

/// <summary>
/// Where a track failed
/// </summary>
public enum TrackFailure
{
    /// <summary>
    /// The source, the conversion or the chain
    /// </summary>
    PipelineFailed,

    /// <summary>
    /// The output of the player
    /// </summary>
    PlayerOutputFailed,
}

/// <summary>
/// The conversion of a connected player and what keeps it from playing with the capabilities it declares now
/// </summary>
/// <param name="BitPerfect">The player asks for bit-perfect</param>
/// <param name="Issues">Why the saved conversion does not hold</param>
public sealed record ConversionPresence(bool BitPerfect, List<Issue> Issues);

/// <summary>
/// The state of the connection to the player's music server
/// </summary>
/// <param name="Connected">The session with the source is open</param>
/// <param name="Error">The code of why it is not: <c>disconnected</c></param>
/// <param name="VolumeError">The code of why the source did not take the volume set on the player's device:
/// <c>roon_unreachable</c>, <c>roon_volume_not_sent</c> or <c>lms_volume_not_sent</c></param>
public sealed record SourcePresence(bool Connected, string? Error, string? VolumeError);

/// <summary>
/// The revision of the assigned profile, and the one the last track was prepared with
/// </summary>
/// <param name="Desired">The revision assigned</param>
/// <param name="Applied">The revision of the last track; <see langword="null"/> until a track uses <paramref name="Desired"/></param>
public sealed record ProfileRevisionPresence(long Desired, long? Applied);

/// <summary>
/// A range of steps, from <paramref name="Start"/> included to <paramref name="End"/> excluded
/// </summary>
/// <param name="Start">The first step</param>
/// <param name="End">The step after the last</param>
public sealed record StepRange(int Start, int End);

/// <summary>
/// The path of the server segment for the playing epoch
/// </summary>
public sealed record SignalPathPresence
{
    #region Constructor

    /// <summary>
    /// The path of <paramref name="epoch"/>, which ends in <paramref name="output"/>
    /// </summary>
    /// <param name="epoch">The epoch the path belongs to</param>
    /// <param name="output">The format the server sends to the player</param>
    /// <param name="steps">The stages from the source to the player</param>
    /// <param name="latency">The common delay the FIRs declare</param>
    /// <param name="compiledHash">The hash of the compiled chain</param>
    /// <param name="chain">The steps the chain runs</param>
    /// <param name="engine">The SoX build that runs the chain</param>
    /// <param name="bitPerfect">The path is bit-perfect</param>
    /// <param name="meters">The measurements of the stream</param>
    internal SignalPathPresence(
        ulong epoch,
        AudioFormat output,
        IReadOnlyList<SignalStep> steps,
        LatencyPresence? latency,
        string compiledHash,
        StepRange chain,
        Backend engine,
        bool bitPerfect,
        StreamMeters? meters)
    {
        this.Epoch = epoch;
        this.Output = output;
        this.Steps = steps;
        this.Latency = latency;
        this.CompiledHash = compiledHash;
        this.Chain = chain;
        this.Engine = engine;
        this.BitPerfect = bitPerfect;
        this.Meters = meters;
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// The measurements of the stream for <paramref name="steps"/>, the steps of the path at the snapshot
    /// </summary>
    /// <param name="steps">The steps of the path at the snapshot</param>
    /// <returns>The measurements; <see langword="null"/> without the meters of the stream</returns>
    internal SignalLive? LiveOf(IReadOnlyList<SignalStep> steps)
    {
        if (this.Meters is null)
            return null;
        StreamView view = this.Meters.View();
        ChainLive? chainLive = null;
        IReadOnlyList<StepClip> clips = [];
        if (view.Chain is ChainView chain)
        {
            if (this.Chain.End > this.Chain.Start)
                chainLive = new ChainLive(chain.Running, chain.Speed, chain.ClippedLive, this.Chain.End - 1);
            clips = SignalPaths.ClipSteps(steps, this.Chain.Start, this.Chain.End, chain.Clips);
        }
        return new SignalLive(view.Front, view.OutputQueueMs, chainLive, clips);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The epoch the path belongs to
    /// </summary>
    internal ulong Epoch { get; }

    /// <summary>
    /// The format the server sends to the player
    /// </summary>
    internal AudioFormat Output { get; }

    /// <summary>
    /// The stages from the source to the player
    /// </summary>
    public IReadOnlyList<SignalStep> Steps { get; init; }

    /// <summary>
    /// The common delay the FIRs declare, in samples at the working rate
    /// </summary>
    public LatencyPresence? Latency { get; }

    /// <summary>
    /// The hash of the compiled chain
    /// </summary>
    public string CompiledHash { get; }

    /// <summary>
    /// The steps of <see cref="Steps"/> the chain runs
    /// </summary>
    public StepRange Chain { get; }

    /// <summary>
    /// The SoX build that runs the chain
    /// </summary>
    public Backend Engine { get; }

    /// <summary>
    /// The player asks for bit-perfect and the server neither converts the rate nor runs effects
    /// </summary>
    public bool BitPerfect { get; }

    /// <summary>
    /// The measurements of the stream, read at every snapshot
    /// </summary>
    internal StreamMeters? Meters { get; }

    /// <summary>
    /// What the measurements of the stream show at the snapshot
    /// </summary>
    public SignalLive? Live { get; init; }

    #endregion
}

/// <summary>
/// The measurements of the playing stream at one instant
/// </summary>
/// <param name="Front">The decoded source the server holds ahead of the chain</param>
/// <param name="OutputQueueMs">Output waiting in the server for the player's credit, in milliseconds</param>
/// <param name="Chain">The SoX chain of the playing track, while one runs it</param>
/// <param name="Clips">The steps that clipped in the playing track, with SoX's exact counts</param>
public sealed record SignalLive(BufferView Front, double OutputQueueMs, ChainLive? Chain, IReadOnlyList<StepClip> Clips);

/// <summary>
/// The SoX chain of the playing track
/// </summary>
/// <param name="Running">The chain runs</param>
/// <param name="Speed">Seconds of audio produced per second of processing</param>
/// <param name="Clipped">SoX's running count of clipped samples, at three significant digits, when its progress line shows it</param>
/// <param name="ClipStep">The step the running count belongs to: the one clipping at the output goes to</param>
public sealed record ChainLive(bool Running, double? Speed, ulong? Clipped, int ClipStep);

/// <summary>
/// A delay in samples at <paramref name="RateHz"/>, and in milliseconds
/// </summary>
/// <param name="Samples">The delay in samples</param>
/// <param name="RateHz">The rate of <paramref name="Samples"/></param>
/// <param name="Milliseconds">The delay in milliseconds</param>
public sealed record LatencyPresence(ulong Samples, uint RateHz, double Milliseconds);

/// <summary>
/// The profile assigned to a player, at the revision it last read
/// </summary>
/// <param name="Id">The profile id</param>
/// <param name="Revision">The revision</param>
internal sealed record ProfileAssignment(string Id, long Revision);

/// <summary>
/// What a track needs from the player settings
/// </summary>
/// <param name="Profile">The assigned profile</param>
/// <param name="Conversion">The saved conversion</param>
internal sealed record TrackSetup(ProfileAssignment? Profile, PlayerConversion Conversion);

/// <summary>
/// The saved settings of a registered player and, when it is connected, the capabilities it declares and why they
/// hold no DSD
/// </summary>
/// <param name="Conversion">The saved conversion</param>
/// <param name="Profile">The id of the assigned profile</param>
/// <param name="Capabilities">The capabilities of the connected player; <see langword="null"/> when it is not connected</param>
/// <param name="DsdCause">Why the connected player takes no DSD</param>
public sealed record ConversionContext(PlayerConversion Conversion, string? Profile, Capabilities? Capabilities, DsdCause? DsdCause);

/// <summary>
/// A player the server keeps the identity and the settings of
/// </summary>
/// <param name="Id">The player id</param>
/// <param name="Name">
/// The name it declared last when it configures itself, the one LuxDSP gave it otherwise; <see langword="null"/> until
/// LuxDSP gives one
/// </param>
/// <param name="Profile">The id of the assigned profile</param>
/// <param name="State">
/// Who configures the player and where its configuration stands: the state of its session when it is connected;
/// otherwise <see cref="PlayerState.Active"/> once LuxDSP saved its configuration
/// </param>
/// <param name="SelfConfigured">The player configures its output itself</param>
public sealed record RegisteredPlayer(string Id, string? Name, string? Profile, PlayerState State, bool SelfConfigured);

/// <summary>
/// The log lines a player sent in one batch
/// </summary>
/// <param name="PlayerId">The player</param>
/// <param name="Dropped">The lines the player dropped before the batch</param>
/// <param name="Lines">The lines, in the order the player wrote them</param>
public sealed record PlayerLogBatch(string PlayerId, ulong Dropped, IReadOnlyList<ReceivedLogLine> Lines);

/// <summary>
/// A log line of a player, timed on the wall clock of the server
/// </summary>
/// <param name="PlayerJiffies">The player clock when the player wrote it</param>
/// <param name="UnixMs">The wall time of the server at <paramref name="PlayerJiffies"/>, in milliseconds since the Unix epoch</param>
/// <param name="Level">The level of the line</param>
/// <param name="Component">The part of the player that wrote it</param>
/// <param name="Message">The text</param>
public sealed record ReceivedLogLine(uint PlayerJiffies, ulong UnixMs, LogLevel Level, string Component, string Message);

/// <summary>
/// Why a profile could not be assigned to a player
/// </summary>
public enum AssignmentError
{
    /// <summary>
    /// The player is not registered
    /// </summary>
    PlayerNotFound,

    /// <summary>
    /// The profile does not exist
    /// </summary>
    ProfileNotFound,
}

/// <summary>
/// The outcome of a profile assignment
/// </summary>
/// <param name="Revision">The revision of the assigned profile; <see langword="null"/> without a profile or on failure</param>
/// <param name="Active">Whether the player is connected</param>
/// <param name="Error">Why the assignment failed; <see langword="null"/> when it succeeded</param>
public sealed record AssignmentResult(long? Revision, bool Active, AssignmentError? Error);

/// <summary>
/// Why a registered player could not be forgotten
/// </summary>
public enum ForgetError
{
    /// <summary>
    /// The player is not registered
    /// </summary>
    NotFound,

    /// <summary>
    /// The player is connected
    /// </summary>
    Connected,
}
