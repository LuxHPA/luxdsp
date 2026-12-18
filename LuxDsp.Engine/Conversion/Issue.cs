// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Common.Converters;
using System.Text;

namespace LuxDsp.Engine.Conversion;

/// <summary>
/// A source as the conversion sees it
/// </summary>
public abstract record Source
{
    /// <summary>
    /// A PCM source
    /// </summary>
    /// <param name="SampleRateHz">Its sample rate</param>
    /// <param name="Bits">Its depth, known for raw PCM and FLAC</param>
    public sealed record Pcm(uint SampleRateHz, ushort? Bits) : Source;

    /// <summary>
    /// A DSD source
    /// </summary>
    /// <param name="BitRateHz">Its bit rate per channel</param>
    public sealed record Dsd(uint BitRateHz) : Source;

    /// <summary>
    /// Whether the source is PCM or DSD
    /// </summary>
    public SourceKind Kind => this is Pcm ? SourceKind.Pcm : SourceKind.Dsd;

    /// <summary>
    /// The sample rate of a PCM source, the bit rate of a DSD one
    /// </summary>
    public uint RateHz => this switch
    {
        Pcm pcm => pcm.SampleRateHz,
        Dsd dsd => dsd.BitRateHz,
        _ => throw new InvalidOperationException("unknown source"),
    };
}

/// <summary>
/// The kind of a source, and of the settings section that applies to it
/// </summary>
public enum SourceKind
{
    /// <summary>
    /// PCM sources
    /// </summary>
    Pcm,

    /// <summary>
    /// DSD sources
    /// </summary>
    Dsd,
}

/// <summary>
/// The settings field an issue concerns
/// </summary>
public enum Field
{
    /// <summary>
    /// Bit-perfect
    /// </summary>
    BitPerfect,

    /// <summary>
    /// The kind of output of a section
    /// </summary>
    Output,

    /// <summary>
    /// The output rate
    /// </summary>
    Rate,

    /// <summary>
    /// The ceiling of the output rate
    /// </summary>
    RateLimit,

    /// <summary>
    /// The output depth
    /// </summary>
    Depth,

    /// <summary>
    /// The dither
    /// </summary>
    Dither,

    /// <summary>
    /// The modulator
    /// </summary>
    Modulator,

    /// <summary>
    /// The resampler
    /// </summary>
    Resampler,

    /// <summary>
    /// The bit rate of an Opus output
    /// </summary>
    Bitrate,

    /// <summary>
    /// The profile assigned to the player
    /// </summary>
    Profile,
}

/// <summary>
/// Why a conversion cannot work
/// </summary>
public enum IssueCode
{
    /// <summary>
    /// The player declares no PCM format the server can render
    /// </summary>
    NoPcmOutput,

    /// <summary>
    /// A DSD output on a player that declares no DSD the modulator produces
    /// </summary>
    NoDsdOutput,

    /// <summary>
    /// The rate the choice leads to is not declared, or the choice leads to none
    /// </summary>
    RateNotAccepted,

    /// <summary>
    /// The depth is not declared at the output rate
    /// </summary>
    DepthNotAccepted,

    /// <summary>
    /// The noise-shaping filter has no design near the output rate
    /// </summary>
    NoiseShapingUnavailable,

    /// <summary>
    /// Dither chosen where every output has 24 bits or more
    /// </summary>
    DitherNotApplicable,

    /// <summary>
    /// A value the section does not offer
    /// </summary>
    ChoiceNotAllowed,

    /// <summary>
    /// Trellis parameters outside the ranges the SoX fork accepts
    /// </summary>
    TrellisOutOfRange,

    /// <summary>
    /// A profile on a bit-perfect player
    /// </summary>
    ProfileWithBitPerfect,

    /// <summary>
    /// An impulse of the profile has no variant at a working rate
    /// </summary>
    FirVariantMissing,

    /// <summary>
    /// The engine lacks an optional effect the profile uses
    /// </summary>
    EngineEffectMissing,

    /// <summary>
    /// Bit-perfect: the player does not accept the source format
    /// </summary>
    SourceNotAccepted,

    /// <summary>
    /// A choice that runs on the Vulkan device, with the CPU engine
    /// </summary>
    VulkanRequired,

    /// <summary>
    /// The device modulator, with a sox_ng2 that does not expose it
    /// </summary>
    DeviceModulatorMissing,

    /// <summary>
    /// The source rate is below the lowest the server plays
    /// </summary>
    SourceRateBelowMinimum,

    /// <summary>
    /// An Opus output on a player that does not declare Opus
    /// </summary>
    OpusNotAccepted,
}

/// <summary>
/// Why a player declares no DSD
/// </summary>
public enum DsdCause
{
    /// <summary>
    /// The device accepts neither native DSD nor a DoP PCM carrier
    /// </summary>
    DeviceWithoutDsd,

    /// <summary>
    /// The player was started without DSD output; the device accepts native DSD or a DoP PCM carrier
    /// </summary>
    PlayerWithoutDsd,

    /// <summary>
    /// The player has software volume, which cannot attenuate DSD, and declares PCM only; the device accepts native
    /// DSD or a DoP PCM carrier
    /// </summary>
    SoftwareVolume,
}

/// <summary>
/// Why a conversion cannot work, with the values the message needs
/// </summary>
/// <param name="Code">What is wrong</param>
public sealed record Issue(IssueCode Code)
{
    #region Public methods

    /// <inheritdoc/>
    public bool Equals(Issue? other) =>
        other is not null && this.SameExceptRates(other) && this.SourceRatesHz.SequenceEqual(other.SourceRatesHz);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(this.Code, this.Section, this.Field, this.RateHz, this.Bits, this.Filter, this.Impulse, HashCode.Combine(this.Effect, this.DsdCause));

    /// <summary>
    /// The issue as a log line: the code, then each value it carries
    /// </summary>
    public override string ToString()
    {
        StringBuilder text = new StringBuilder(SnakeCaseEnumConverter<IssueCode>.Name(this.Code));
        if (this.Section is SourceKind section)
            text.Append(" for ").Append(section).Append(" sources");
        if (this.Field is Field field)
            text.Append(" (").Append(field).Append(')');
        if (this.SourceRatesHz.Count > 0)
            text.Append(" source rates [").AppendJoin(", ", this.SourceRatesHz).Append(']');
        if (this.RateHz is uint rate)
            text.Append(" at ").Append(rate).Append(" Hz");
        if (this.Bits is ushort bits)
            text.Append(' ').Append(bits).Append(" bits");
        if (this.Filter is ShapingFilter filter)
            text.Append(" filter ").Append(SnakeCaseEnumConverter<ShapingFilter>.Name(filter));
        if (this.Impulse is not null)
            text.Append(" impulse \"").Append(this.Impulse).Append('"');
        if (this.Effect is not null)
            text.Append(" effect ").Append(this.Effect);
        if (this.DsdCause is DsdCause cause)
            text.Append(" cause ").Append(SnakeCaseEnumConverter<DsdCause>.Name(cause));
        return text.ToString();
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// An impulse of the profile has no variant at <paramref name="rateHz"/>
    /// </summary>
    /// <param name="impulse">Name of the FIR impulse</param>
    /// <param name="rateHz">The rate</param>
    /// <returns>The issue</returns>
    internal static Issue MissingVariant(string impulse, uint rateHz) =>
        new Issue(IssueCode.FirVariantMissing) { Field = Conversion.Field.Profile, Impulse = impulse, RateHz = rateHz };

    /// <summary>
    /// The engine lacks the optional <paramref name="effect"/> the profile uses
    /// </summary>
    /// <param name="effect">Name of the SoX effect</param>
    /// <returns>The issue</returns>
    internal static Issue MissingEffect(string effect) =>
        new Issue(IssueCode.EngineEffectMissing) { Field = Conversion.Field.Profile, Effect = effect };

    /// <summary>
    /// Gives <paramref name="cause"/> to the <see cref="IssueCode.NoDsdOutput"/> issues among <paramref name="issues"/>
    /// </summary>
    /// <param name="issues">The issues</param>
    /// <param name="cause">Why the player takes no DSD; <see langword="null"/> when it is not known</param>
    internal static void ExplainDsd(List<Issue> issues, DsdCause? cause)
    {
        for (int index = 0; index < issues.Count; index++)
        {
            if (issues[index].Code == IssueCode.NoDsdOutput)
                issues[index] = issues[index] with { DsdCause = cause };
        }
    }

    /// <summary>
    /// The issue for <paramref name="field"/> of the settings of <paramref name="section"/> sources
    /// </summary>
    /// <param name="section">The source kind whose settings are concerned</param>
    /// <param name="field">The settings field concerned</param>
    /// <returns>The issue</returns>
    internal Issue At(SourceKind section, Field field) => this with { Section = section, Field = field };

    /// <summary>
    /// The issue for the rate of <paramref name="source"/>
    /// </summary>
    /// <param name="source">The source</param>
    /// <returns>The issue</returns>
    internal Issue For(Source source) => this with { SourceRatesHz = [source.RateHz] };

    /// <summary>
    /// The issue at the output rate <paramref name="rateHz"/>
    /// </summary>
    /// <param name="rateHz">The output rate</param>
    /// <returns>The issue</returns>
    internal Issue Rate(uint rateHz) => this with { RateHz = rateHz };

    /// <summary>
    /// Adds the issue to <paramref name="issues"/>, joining its source rates to an equal one
    /// </summary>
    /// <param name="issues">The issues</param>
    internal void MergeInto(List<Issue> issues)
    {
        foreach (Issue existing in issues)
        {
            if (this.SameExceptRates(existing))
            {
                foreach (uint rate in this.SourceRatesHz)
                {
                    if (!existing.SourceRatesHz.Contains(rate))
                        existing.SourceRatesHz.Add(rate);
                }
                return;
            }
        }
        issues.Add(this);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Whether <paramref name="other"/> carries the same values, the source rates aside
    /// </summary>
    /// <param name="other">The other issue</param>
    /// <returns>Whether the values are the same</returns>
    private bool SameExceptRates(Issue other) =>
        this.Code == other.Code
        && this.Section == other.Section
        && this.Field == other.Field
        && this.RateHz == other.RateHz
        && this.Bits == other.Bits
        && this.Filter == other.Filter
        && this.Impulse == other.Impulse
        && this.Effect == other.Effect
        && this.DsdCause == other.DsdCause;

    #endregion

    #region Properties

    /// <summary>
    /// The source kind whose settings are concerned
    /// </summary>
    public SourceKind? Section { get; init; }

    /// <summary>
    /// The settings field concerned
    /// </summary>
    public Field? Field { get; init; }

    /// <summary>
    /// The source rates affected
    /// </summary>
    public List<uint> SourceRatesHz { get; init; } = [];

    /// <summary>
    /// The output rate concerned
    /// </summary>
    public uint? RateHz { get; init; }

    /// <summary>
    /// The output depth concerned
    /// </summary>
    public ushort? Bits { get; init; }

    /// <summary>
    /// The noise-shaping filter concerned
    /// </summary>
    public ShapingFilter? Filter { get; init; }

    /// <summary>
    /// The rates at which <see cref="Filter"/> is available, from the lowest; empty without a filter
    /// </summary>
    public List<uint> FilterRatesHz => this.Filter is ShapingFilter filter ? filter.RatesOf() : [];

    /// <summary>
    /// Name of the FIR impulse concerned
    /// </summary>
    public string? Impulse { get; init; }

    /// <summary>
    /// Name of the SoX effect concerned
    /// </summary>
    public string? Effect { get; init; }

    /// <summary>
    /// Why the player takes no DSD, on <see cref="IssueCode.NoDsdOutput"/> when it is known
    /// </summary>
    public DsdCause? DsdCause { get; init; }

    #endregion
}

/// <summary>
/// A track that does not play because of its conversion
/// </summary>
internal sealed class ConversionRefusal : Exception
{
    #region Constructor

    /// <summary>
    /// Creates the refusal
    /// </summary>
    /// <param name="issues">Why the conversion cannot play the track</param>
    public ConversionRefusal(List<Issue> issues)
        : base($"conversion refused: {string.Join("; ", issues)}")
    {
        this.Issues = issues;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The refusal of one issue
    /// </summary>
    /// <param name="issue">The issue</param>
    /// <returns>The refusal</returns>
    public static ConversionRefusal One(Issue issue) => new ConversionRefusal([issue]);

    /// <summary>
    /// The issues of a refusal anywhere in the chain of <paramref name="error"/>
    /// </summary>
    /// <param name="error">The failure</param>
    /// <returns>The issues; empty when the chain holds no refusal</returns>
    public static List<Issue> IssuesOf(Exception error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is ConversionRefusal refusal)
                return [.. refusal.Issues];
        }
        return [];
    }

    #endregion

    #region Properties

    /// <summary>
    /// Why the conversion cannot play the track
    /// </summary>
    public List<Issue> Issues { get; }

    #endregion
}
