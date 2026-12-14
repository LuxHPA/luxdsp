using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.SignalPath;
using LuxHPA.Protocol.Messages;

namespace LuxDsp.Engine.Players;

/// <summary>
/// A connected player as the API shows it
/// </summary>
/// <param name="Id">The player id</param>
/// <param name="Name">The name the player declares</param>
/// <param name="Profile">The id of the assigned profile</param>
/// <param name="Conversion">The saved conversion and what keeps it from playing</param>
/// <param name="Info">The player information of its <c>Hello</c>, or of its last <c>PlayerInfoChanged</c></param>
/// <param name="Addresses">Where its connections come from</param>
/// <param name="Capabilities">The formats the player accepts now</param>
/// <param name="DsdCause">Why the player takes no DSD, when it takes none and the cause is known</param>
/// <param name="Output">The output the player opened for the playing epoch</param>
/// <param name="Playback">The last playback status</param>
/// <param name="Source">The connection to the player's music server</param>
/// <param name="ProfileRevision">The revision of the assigned profile, and the one the last track was prepared with</param>
/// <param name="SignalPath">The path of the playing epoch</param>
/// <param name="CapacityWait">The player waits for a free pipeline before it can play</param>
/// <param name="PlayerJiffies">The latest reading of the player's clock</param>
public sealed record PlayerPresence(
    string Id,
    string Name,
    string? Profile,
    ConversionPresence Conversion,
    PlayerInfo Info,
    PlayerAddresses Addresses,
    Capabilities Capabilities,
    DsdCause? DsdCause,
    OutputDevice? Output,
    PlaybackPresence? Playback,
    SourcePresence Source,
    ProfileRevisionPresence? ProfileRevision,
    SignalPathPresence? SignalPath,
    bool CapacityWait,
    uint PlayerJiffies);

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
/// <param name="Name">The name it declared last</param>
/// <param name="Profile">The id of the assigned profile</param>
public sealed record RegisteredPlayer(string Id, string Name, string? Profile);

/// <summary>
/// A log request to a player
/// </summary>
public abstract record LogQuery
{
    /// <summary>
    /// The log lines after <paramref name="AfterSequence"/>, at most <paramref name="MaxLines"/>
    /// </summary>
    /// <param name="AfterSequence">The last line already read</param>
    /// <param name="MaxLines">The lines to return at most</param>
    public sealed record Lines(ulong AfterSequence, uint MaxLines) : LogQuery;

    /// <summary>
    /// Sets the player's log level
    /// </summary>
    /// <param name="Value">The level</param>
    public sealed record Level(LogLevel Value) : LogQuery;
}

/// <summary>
/// A player's reply to a log request, with both clocks read on its arrival
/// </summary>
/// <param name="Message">The reply: <c>LogLines</c> or <c>LogLevelApplied</c></param>
/// <param name="PlayerJiffies">The player's jiffies when the reply arrived</param>
/// <param name="UnixMs">The server's wall clock when the reply arrived, in milliseconds since the Unix epoch</param>
public sealed record LogReply(ControlMessage Message, uint PlayerJiffies, ulong UnixMs)
{
    #region Public methods

    /// <summary>
    /// Server wall time, in milliseconds since the Unix epoch, of <paramref name="jiffies"/> read on the player before
    /// the reply, within the 32-bit span of the clock. The jiffies of the reply are an estimate: a reading up to a
    /// second ahead of it counts as the arrival.
    /// </summary>
    /// <param name="jiffies">The player's jiffies of a reading</param>
    /// <returns>The server wall time of the reading, in milliseconds since the Unix epoch</returns>
    public ulong UnixMsOf(uint jiffies)
    {
        uint age = unchecked(this.PlayerJiffies - jiffies);
        if (age > uint.MaxValue - 1000)
            age = 0;
        return this.UnixMs > age ? this.UnixMs - age : 0;
    }

    #endregion
}

/// <summary>
/// Why a log request found no answer
/// </summary>
public enum LogExchangeError
{
    /// <summary>
    /// The player is not connected, or disconnected before answering
    /// </summary>
    NotConnected,

    /// <summary>
    /// The player has too many pending log requests
    /// </summary>
    Busy,

    /// <summary>
    /// The player did not answer in time
    /// </summary>
    Timeout,
}

/// <summary>
/// The outcome of a log request: the reply, or why there is none
/// </summary>
/// <param name="Reply">The player's reply; <see langword="null"/> when the request failed</param>
/// <param name="Error">Why the request found no answer; <see langword="null"/> when the player replied</param>
public sealed record LogExchangeResult(LogReply? Reply, LogExchangeError? Error);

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
