// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Pipeline;
using LuxDsp.Sources;
using LuxHPA.Protocol.Messages;
using System.Numerics;

namespace LuxDsp.Engine.Conversion;

/// <summary>
/// What reaches the player for one source
/// </summary>
/// <param name="Output">The format the player receives</param>
/// <param name="Processing">How the source becomes it</param>
internal sealed record Decision(AudioFormat Output, Processing Processing);

/// <summary>
/// How the source becomes the output
/// </summary>
internal abstract record Processing
{
    /// <summary>
    /// The samples or the bitstream pass unchanged, at most in a wider container
    /// </summary>
    public sealed record Untouched : Processing;

    /// <summary>
    /// The source is converted to the working rate, where the profile runs, and quantized once at the end
    /// </summary>
    /// <param name="WorkingRateHz">
    /// The rate the profile runs at; the DSD output rate when a PCM source is modulated without a profile
    /// </param>
    /// <param name="Resampler">The rate conversions of the path</param>
    /// <param name="Quantizer">The last stage</param>
    public sealed record Converted(uint WorkingRateHz, Resampler Resampler, Quantizer Quantizer) : Processing;
}

/// <summary>
/// The profile a player has attached, as the conversion sees it
/// </summary>
internal enum AttachedProfile
{
    /// <summary>
    /// No profile
    /// </summary>
    None,

    /// <summary>
    /// A profile whose elements leave the signal unchanged; its chain still runs at the working rate
    /// </summary>
    WithoutEffects,

    /// <summary>
    /// A profile that changes the signal
    /// </summary>
    WithEffects,
}

/// <summary>
/// The last stage of a converted path
/// </summary>
internal abstract record Quantizer
{
    /// <summary>
    /// The output keeps the working precision or is wide enough not to need dither
    /// </summary>
    public sealed record None : Quantizer;

    /// <summary>
    /// Dither to <paramref name="Bits"/>
    /// </summary>
    /// <param name="Bits">The output depth</param>
    /// <param name="Dither">The dither</param>
    public sealed record Dithered(ushort Bits, Dither Dither) : Quantizer;

    /// <summary>
    /// Rate conversion to <paramref name="RateHz"/>, unless the working rate is already there, followed by the
    /// modulator, which modulates at its input rate
    /// </summary>
    /// <param name="RateHz">The DSD output rate</param>
    /// <param name="Modulator">The modulator</param>
    public sealed record Sdm(uint RateHz, Modulator Modulator) : Quantizer;

    /// <summary>
    /// The Opus encoder at <paramref name="BitrateKbps"/>, at the working rate of 48 kHz
    /// </summary>
    /// <param name="BitrateKbps">The bit rate the encoder aims at</param>
    public sealed record Opus(uint BitrateKbps) : Quantizer;
}

/// <summary>
/// The formats of a player the server renders to: stereo integer PCM, stereo DSD and Opus
/// </summary>
internal sealed class Dac
{
    #region Fields

    /// <summary>
    /// The stereo integer PCM formats the player declares
    /// </summary>
    private readonly List<AudioFormat.Pcm> _pcm = [];

    /// <summary>
    /// The stereo DSD formats the player declares
    /// </summary>
    private readonly List<AudioFormat.Dsd> _dsd = [];

    #endregion

    #region Constructor

    /// <summary>
    /// The formats of <paramref name="capabilities"/>
    /// </summary>
    /// <param name="capabilities">The capabilities of the player</param>
    public Dac(Capabilities capabilities)
    {
        foreach (AudioFormat format in capabilities.Formats)
        {
            switch (format)
            {
                case AudioFormat.Pcm pcm when pcm.SampleType == PcmSampleType.SignedInteger && pcm.Channels == PipelineFormat.OutputChannels:
                    this._pcm.Add(pcm);
                    break;
                case AudioFormat.Dsd dsd when dsd.Channels == PipelineFormat.OutputChannels:
                    this._dsd.Add(dsd);
                    break;
                case AudioFormat.Opus opus:
                    this.Opus = opus;
                    break;
            }
        }
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The declared PCM rates, ascending
    /// </summary>
    /// <returns>The rates</returns>
    public SortedSet<uint> PcmRates() => [.. this._pcm.Select(format => format.SampleRateHz)];

    /// <summary>
    /// The highest declared PCM rate <paramref name="accept"/> takes
    /// </summary>
    /// <param name="accept">Whether a rate is acceptable</param>
    /// <returns>The rate; <see langword="null"/> when <paramref name="accept"/> takes none</returns>
    public uint? HighestPcm(Func<uint, bool> accept)
    {
        foreach (uint rate in this.PcmRates().Reverse())
        {
            if (accept(rate))
                return rate;
        }
        return null;
    }

    /// <summary>
    /// The highest declared rate up to <paramref name="ceiling"/> in <paramref name="familyHz"/>, when the source has a
    /// family
    /// </summary>
    /// <param name="familyHz">The family of the source; <see langword="null"/> when it has none</param>
    /// <param name="ceiling">The highest rate allowed</param>
    /// <returns>The rate; <see langword="null"/> when none is declared</returns>
    public uint? HighestInFamily(uint? familyHz, uint ceiling) =>
        this.HighestPcm(rate => rate <= ceiling && familyHz is not null && Conversions.Family(rate) == familyHz);

    /// <summary>
    /// The depths declared at <paramref name="rateHz"/>, ascending
    /// </summary>
    /// <param name="rateHz">The rate</param>
    /// <returns>The depths, in bits</returns>
    public SortedSet<ushort> Depths(uint rateHz) =>
        [.. this._pcm.Where(format => format.SampleRateHz == rateHz).Select(format => format.ValidBits)];

    /// <summary>
    /// The PCM format at <paramref name="rateHz"/> with <paramref name="bits"/>, if declared
    /// </summary>
    /// <param name="rateHz">The rate</param>
    /// <param name="bits">The depth</param>
    /// <returns>The format; <see langword="null"/> when it is not declared</returns>
    public AudioFormat.Pcm? PcmFormat(uint rateHz, ushort bits) =>
        this._pcm.Find(format => format.SampleRateHz == rateHz && format.ValidBits == bits);

    /// <summary>
    /// The DSD format at <paramref name="rateHz"/>, if declared
    /// </summary>
    /// <param name="rateHz">The DSD bit rate</param>
    /// <returns>The format; <see langword="null"/> when it is not declared</returns>
    public AudioFormat.Dsd? DsdFormat(uint rateHz) => this._dsd.Find(format => format.BitRateHz == rateHz);

    /// <summary>
    /// Declared DSD rates the modulator can produce, ascending
    /// </summary>
    /// <returns>The rates</returns>
    public List<uint> ModulatedRates() => [.. SourceFormat.DsdRatesHz.Where(rate => this.DsdFormat(rate) is not null)];

    #endregion

    #region Properties

    /// <summary>
    /// The Opus format the player declares, if any
    /// </summary>
    public AudioFormat.Opus? Opus { get; }

    #endregion
}

/// <summary>
/// The decision for one source, or the issue that keeps it from playing
/// </summary>
/// <param name="Decision">What reaches the player; <see langword="null"/> when the source cannot play</param>
/// <param name="Issue">Why the source cannot play; <see langword="null"/> when it plays</param>
internal sealed record DecisionOutcome(Decision? Decision, Issue? Issue);

/// <summary>
/// The decisions of the conversion: the output each source gets and what keeps a conversion from playing
/// </summary>
internal static partial class Conversions
{
    #region Constants

    /// <summary>
    /// The PCM family of the DSD rates
    /// </summary>
    private const uint DsdFamilyHz = 44_100;

    #endregion

    #region Static fields

    /// <summary>
    /// The rate families and their bases: a rate is in a family when it is one of its bases times a power of two
    /// </summary>
    private static readonly RateFamily[] s_families = [new RateFamily(44_100, [11_025]), new RateFamily(48_000, [8_000, 12_000])];

    #endregion

    #region Public methods

    /// <summary>
    /// The family of a rate, from <see cref="s_families"/>
    /// </summary>
    /// <param name="rateHz">The rate</param>
    /// <returns>The family, named by its common rate; <see langword="null"/> when the rate is in none</returns>
    public static uint? Family(uint rateHz)
    {
        foreach (RateFamily family in s_families)
        {
            foreach (uint root in family.Bases)
            {
                if (rateHz % root == 0 && BitOperations.IsPow2(rateHz / root))
                    return family.Family;
            }
        }
        return null;
    }

    /// <summary>
    /// The output for <paramref name="source"/>. <paramref name="profile"/> is the profile of the player,
    /// <paramref name="backend"/> where the chain runs.
    /// </summary>
    /// <param name="conversion">The conversion of the player</param>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="source">The source</param>
    /// <param name="profile">The profile of the player</param>
    /// <param name="backend">Where the chain runs</param>
    /// <returns>The decision, or the issue that keeps the source from playing</returns>
    public static DecisionOutcome Decide(
        PlayerConversion conversion,
        Capabilities capabilities,
        Source source,
        AttachedProfile profile,
        ChainBackend backend)
    {
        Dac dac = new Dac(capabilities);
        if (conversion.BitPerfect)
            return BitPerfect(dac, source);
        return conversion.Mode switch
        {
            Mode.Automatic => Automatic(dac, source, profile, backend.DefaultResampler),
            Mode.PerSource perSource => PerSource(dac, source.Kind == SourceKind.Pcm ? perSource.Pcm : perSource.Dsd, source, profile, backend),
            Mode.Opus opus => Opus(dac, opus, backend.DefaultResampler),
            _ => throw new InvalidOperationException("unknown conversion mode"),
        };
    }

    /// <summary>
    /// What keeps a saved conversion from playing every announced source on a player with these capabilities and
    /// this backend. Bit-perfect is checked per track.
    /// </summary>
    /// <param name="conversion">The saved conversion</param>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="backend">Where the chain runs</param>
    /// <returns>The issues; empty when the conversion plays every source</returns>
    public static List<Issue> Validate(PlayerConversion conversion, Capabilities capabilities, ChainBackend backend)
    {
        if (conversion.BitPerfect)
            return new List<Issue>();
        List<Issue> issues;
        if (conversion.Mode is Mode.PerSource perSource)
        {
            issues = SectionIssues(capabilities, SourceKind.Pcm, perSource.Pcm, backend);
            issues.AddRange(SectionIssues(capabilities, SourceKind.Dsd, perSource.Dsd, backend));
            return issues;
        }
        issues = new List<Issue>();
        foreach (Source source in Sources())
        {
            Decide(conversion, capabilities, source, AttachedProfile.WithEffects, backend).Issue?.MergeInto(issues);
        }
        return issues;
    }

    /// <summary>
    /// What keeps <paramref name="section"/> from playing every announced source of <paramref name="kind"/>
    /// </summary>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="kind">The kind of the sources</param>
    /// <param name="section">The output section</param>
    /// <param name="backend">Where the chain runs</param>
    /// <returns>The issues; empty when the section plays every source</returns>
    public static List<Issue> SectionIssues(Capabilities capabilities, SourceKind kind, Section section, ChainBackend backend)
    {
        Dac dac = new Dac(capabilities);
        List<Issue> issues = new List<Issue>();
        bool dithered = false;
        foreach (Source source in Sources())
        {
            if (source.Kind != kind)
                continue;
            DecisionOutcome outcome = PerSource(dac, section, source, AttachedProfile.WithEffects, backend);
            outcome.Issue?.MergeInto(issues);
            if (outcome.Decision?.Processing is Processing.Converted converted && converted.Quantizer is Quantizer.Dithered)
                dithered = true;
        }
        if (section is Section.Pcm pcm && pcm.Dither is not Dither.None && !dithered && issues.Count == 0)
            issues.Add(new Issue(IssueCode.DitherNotApplicable).At(kind, Field.Dither));
        return issues;
    }

    /// <summary>
    /// The rates the profile chain may run at with this conversion: every announced source that reaches a converted
    /// output, as with a profile
    /// </summary>
    /// <param name="conversion">The conversion of the player</param>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="backend">Where the chain runs</param>
    /// <returns>The working rates, ascending</returns>
    public static SortedSet<uint> WorkingRates(PlayerConversion conversion, Capabilities capabilities, ChainBackend backend)
    {
        SortedSet<uint> rates = new SortedSet<uint>();
        foreach (Source source in Sources())
        {
            if (Decide(conversion, capabilities, source, AttachedProfile.WithEffects, backend).Decision?.Processing is Processing.Converted converted)
                rates.Add(converted.WorkingRateHz);
        }
        return rates;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The untouched output of a bit-perfect conversion, or why the player cannot take the source as it is
    /// </summary>
    /// <param name="dac">The formats of the player</param>
    /// <param name="source">The source</param>
    /// <returns>The decision, or the issue that keeps the source from playing</returns>
    private static DecisionOutcome BitPerfect(Dac dac, Source source)
    {
        Issue refused = new Issue(IssueCode.SourceNotAccepted).At(source.Kind, Field.BitPerfect).For(source);
        AudioFormat? output;
        if (source is Source.Pcm pcm)
        {
            // The widest depth declared at the source rate, when it holds the source samples
            SortedSet<ushort> depths = dac.Depths(pcm.SampleRateHz);
            if (depths.Count == 0 || (pcm.Bits is ushort bits && depths.Max < bits))
                return new DecisionOutcome(null, refused with { Bits = pcm.Bits });
            output = dac.PcmFormat(pcm.SampleRateHz, depths.Max);
        }
        else
        {
            output = dac.DsdFormat(source.RateHz);
        }
        if (output is null)
            return new DecisionOutcome(null, refused);
        return new DecisionOutcome(new Decision(output, new Processing.Untouched()), null);
    }

    /// <summary>
    /// The output the server picks by itself: the source rate where the player takes it, the highest of its family
    /// otherwise, native or modulated DSD for DSD sources
    /// </summary>
    /// <param name="dac">The formats of the player</param>
    /// <param name="source">The source</param>
    /// <param name="profile">The profile of the player</param>
    /// <param name="resampler">The default resampler of the chains</param>
    /// <returns>The decision, or the issue that keeps the source from playing</returns>
    private static DecisionOutcome Automatic(Dac dac, Source source, AttachedProfile profile, Resampler resampler)
    {
        if (source is Source.Pcm pcm)
        {
            if (dac.Depths(pcm.SampleRateHz).Count > 0)
                return new DecisionOutcome(AutomaticPcmAt(dac, pcm.SampleRateHz, resampler), null);
            List<uint> modulated = dac.ModulatedRates();
            if (dac.HighestPcm(_ => true) is null && modulated.Count > 0)
            {
                // A player without PCM gets the source modulated to its highest DSD rate
                return new DecisionOutcome(DsdDecision(dac, source, profile, modulated[modulated.Count - 1], Modulator.Default, resampler), null);
            }
            return AutomaticPcmInFamily(dac, Family(pcm.SampleRateHz), source, resampler);
        }
        uint bitRate = source.RateHz;
        if (profile != AttachedProfile.WithEffects && dac.DsdFormat(bitRate) is AudioFormat.Dsd native)
            return new DecisionOutcome(new Decision(native, new Processing.Untouched()), null);
        List<uint> rates = dac.ModulatedRates();
        if (rates.Count == 0)
            return AutomaticPcmInFamily(dac, DsdFamilyHz, source, resampler);
        uint target = rates.Contains(bitRate) ? bitRate : rates[rates.Count - 1];
        return new DecisionOutcome(DsdDecision(dac, source, profile, target, Modulator.Default, resampler), null);
    }

    /// <summary>
    /// The Opus output at the chosen bit rate: every source goes to 48 kHz with the default resampler of the chains and
    /// is encoded without dither, or why the player cannot take it
    /// </summary>
    /// <param name="dac">The formats of the player</param>
    /// <param name="opus">The Opus output section, with its bit rate</param>
    /// <param name="resampler">The default resampler of the chains</param>
    /// <returns>The decision, or the issue that keeps the player from Opus</returns>
    private static DecisionOutcome Opus(Dac dac, Mode.Opus opus, Resampler resampler)
    {
        if (dac.Opus is not AudioFormat.Opus output)
            return new DecisionOutcome(null, new Issue(IssueCode.OpusNotAccepted) { Field = Field.Output });
        if (!OpusBitratesKbps.Contains(opus.BitrateKbps))
            return new DecisionOutcome(null, new Issue(IssueCode.ChoiceNotAllowed) { Field = Field.Bitrate });
        return new DecisionOutcome(new Decision(output, new Processing.Converted(OpusRateHz, resampler, new Quantizer.Opus(opus.BitrateKbps))), null);
    }

    /// <summary>
    /// The PCM output at <paramref name="rate"/>: the highest depth, TPDF below 24 bits, the default resampler of the chains
    /// </summary>
    /// <param name="dac">The formats of the player</param>
    /// <param name="rate">The declared rate</param>
    /// <param name="resampler">The default resampler of the chains</param>
    /// <returns>The decision</returns>
    private static Decision AutomaticPcmAt(Dac dac, uint rate, Resampler resampler)
    {
        ushort bits = dac.Depths(rate).Max;
        return PcmDecision(dac, rate, bits, bits < UnditheredBits ? new Dither.Tpdf() : new Dither.None(), resampler);
    }

    /// <summary>
    /// The PCM output at the highest rate of the family, otherwise at the highest of all
    /// </summary>
    /// <param name="dac">The formats of the player</param>
    /// <param name="familyHz">The family of the source; <see langword="null"/> when it has none</param>
    /// <param name="source">The source</param>
    /// <param name="resampler">The default resampler of the chains</param>
    /// <returns>The decision, or the issue when the player declares no PCM rate</returns>
    private static DecisionOutcome AutomaticPcmInFamily(Dac dac, uint? familyHz, Source source, Resampler resampler)
    {
        uint? rate = dac.HighestInFamily(familyHz, uint.MaxValue) ?? dac.HighestPcm(_ => true);
        if (rate is not uint found)
            return new DecisionOutcome(null, new Issue(IssueCode.NoPcmOutput).At(source.Kind, Field.Output).For(source));
        return new DecisionOutcome(AutomaticPcmAt(dac, found, resampler), null);
    }

    /// <summary>
    /// The output <paramref name="section"/> asks for, or why the player cannot take it
    /// </summary>
    /// <param name="dac">The formats of the player</param>
    /// <param name="section">The output section for the kind of <paramref name="source"/></param>
    /// <param name="source">The source</param>
    /// <param name="profile">The profile of the player</param>
    /// <param name="backend">Where the chain runs</param>
    /// <returns>The decision, or the issue that keeps the source from playing</returns>
    private static DecisionOutcome PerSource(Dac dac, Section section, Source source, AttachedProfile profile, ChainBackend backend)
    {
        SourceKind kind = source.Kind;
        Resampler resampler = section is Section.Pcm pcmSection ? pcmSection.Resampler : ((Section.Dsd)section).Resampler;

        // `rate` takes a phase only from the medium quality up
        if (!backend.QualitiesFor(kind).Contains(resampler.Quality)
            || ((resampler.Quality == Quality.Quick || resampler.Quality == Quality.Low) && resampler.Phase != Phase.Linear))
        {
            return new DecisionOutcome(null, new Issue(IssueCode.ChoiceNotAllowed).At(kind, Field.Resampler));
        }
        if (section is Section.Pcm pcm)
            return PcmPerSource(dac, pcm, source);
        return DsdPerSource(dac, (Section.Dsd)section, source, profile, backend);
    }

    /// <summary>
    /// The PCM output the section asks for, or why the player cannot take it
    /// </summary>
    /// <param name="dac">The formats of the player</param>
    /// <param name="pcm">The PCM output section</param>
    /// <param name="source">The source</param>
    /// <returns>The decision, or the issue that keeps the source from playing</returns>
    private static DecisionOutcome PcmPerSource(Dac dac, Section.Pcm pcm, Source source)
    {
        SourceKind kind = source.Kind;
        if (pcm.Dither is Dither.None none && none.WhenNeeded)
            return new DecisionOutcome(null, new Issue(IssueCode.ChoiceNotAllowed).At(kind, Field.Dither));
        RateOutcome resolved = PcmOutputRate(dac, kind, pcm.Rate, pcm.RateLimitHz, source);
        if (resolved.Rate is not uint rate)
            return new DecisionOutcome(null, resolved.Issue);
        ushort bits;
        if (pcm.Depth is Depth.Fixed fixedDepth)
        {
            if (!dac.Depths(rate).Contains(fixedDepth.Bits))
                return new DecisionOutcome(null, new Issue(IssueCode.DepthNotAccepted).At(kind, Field.Depth).For(source).Rate(rate) with { Bits = fixedDepth.Bits });
            bits = fixedDepth.Bits;
        }
        else
        {
            bits = dac.Depths(rate).Max;
        }
        if (pcm.Dither is Dither.NoiseShaping shaping && bits < UnditheredBits && !shaping.Filter.AvailableAt(rate))
            return new DecisionOutcome(null, new Issue(IssueCode.NoiseShapingUnavailable).At(kind, Field.Dither).For(source).Rate(rate) with { Filter = shaping.Filter });
        return new DecisionOutcome(PcmDecision(dac, rate, bits, pcm.Dither, pcm.Resampler), null);
    }

    /// <summary>
    /// The DSD output the section asks for, or why the player cannot take it
    /// </summary>
    /// <param name="dac">The formats of the player</param>
    /// <param name="dsd">The DSD output section</param>
    /// <param name="source">The source</param>
    /// <param name="profile">The profile of the player</param>
    /// <param name="backend">Where the chain runs</param>
    /// <returns>The decision, or the issue that keeps the source from playing</returns>
    private static DecisionOutcome DsdPerSource(Dac dac, Section.Dsd dsd, Source source, AttachedProfile profile, ChainBackend backend)
    {
        SourceKind kind = source.Kind;
        List<uint> modulated = dac.ModulatedRates();
        if (modulated.Count == 0)
            return new DecisionOutcome(null, new Issue(IssueCode.NoDsdOutput).At(kind, Field.Output).For(source));
        uint target;
        switch (dsd.Rate)
        {
            case DsdRate.Source:
                // The source rate while the player takes it, otherwise the highest lower rate it takes
                if (source is not Source.Dsd dsdSource)
                    return new DecisionOutcome(null, new Issue(IssueCode.ChoiceNotAllowed).At(kind, Field.Rate));
                uint lower = modulated.FindLast(rate => rate <= dsdSource.BitRateHz);
                if (lower == 0)
                    return new DecisionOutcome(null, new Issue(IssueCode.RateNotAccepted).At(kind, Field.Rate).For(source));
                target = lower;
                break;
            case DsdRate.Fixed fixedRate:
                target = fixedRate.Hz;
                break;
            default:
                target = modulated[modulated.Count - 1];
                break;
        }
        if (source is Source.Dsd sourceDsd
            && sourceDsd.BitRateHz == target
            && profile != AttachedProfile.WithEffects
            && dac.DsdFormat(target) is AudioFormat.Dsd native)
        {
            return new DecisionOutcome(new Decision(native, new Processing.Untouched()), null);
        }
        if (!modulated.Contains(target))
            return new DecisionOutcome(null, new Issue(IssueCode.RateNotAccepted).At(kind, Field.Rate).For(source).Rate(target));
        if (dsd.Modulator.Trellis is Trellis trellis
            && (trellis.Order < Trellis.MinOrder || trellis.Order > Trellis.MaxOrder
                || trellis.Paths < Trellis.MinPaths || trellis.Paths > Trellis.MaxPaths
                || trellis.Latency < Trellis.MinLatency || trellis.Latency > Trellis.MaxLatency))
        {
            return new DecisionOutcome(null, new Issue(IssueCode.TrellisOutOfRange).At(kind, Field.Modulator));
        }
        if (dsd.Modulator.Kind == ModulatorKind.SdmVulkan)
        {
            // The device modulator takes no options; it runs every DSD rate of the 44.1 kHz family the server
            // produces, in stereo
            if (dsd.Modulator.Filter != SdmFilter.Default || dsd.Modulator.Trellis is not null)
                return new DecisionOutcome(null, new Issue(IssueCode.ChoiceNotAllowed).At(kind, Field.Modulator));
            if (backend is ChainBackend.Cpu)
                return new DecisionOutcome(null, new Issue(IssueCode.VulkanRequired).At(kind, Field.Modulator));
            if (backend is ChainBackend.Vulkan vulkan && !vulkan.DeviceModulator)
                return new DecisionOutcome(null, new Issue(IssueCode.DeviceModulatorMissing).At(kind, Field.Modulator));
        }
        return new DecisionOutcome(DsdDecision(dac, source, profile, target, dsd.Modulator, dsd.Resampler), null);
    }

    /// <summary>
    /// The PCM output rate the choice leads to, or why it leads to none the player declares
    /// </summary>
    /// <param name="dac">The formats of the player</param>
    /// <param name="kind">The kind of the source</param>
    /// <param name="rate">The rate choice</param>
    /// <param name="limit">The highest rate allowed; <see langword="null"/> without a limit</param>
    /// <param name="source">The source</param>
    /// <returns>The rate, or the issue that keeps the choice from a declared rate</returns>
    private static RateOutcome PcmOutputRate(Dac dac, SourceKind kind, PcmRate rate, uint? limit, Source source)
    {
        if (limit is not null && rate is PcmRate.Fixed)
            return new RateOutcome(null, new Issue(IssueCode.ChoiceNotAllowed).At(kind, Field.RateLimit));
        uint ceiling = limit ?? uint.MaxValue;
        uint? sourceFamily = source is Source.Pcm pcm ? Family(pcm.SampleRateHz) : DsdFamilyHz;
        uint? resolved;
        switch (rate)
        {
            case PcmRate.Source:
                if (source is not Source.Pcm pcmSource)
                    return new RateOutcome(null, new Issue(IssueCode.ChoiceNotAllowed).At(kind, Field.Rate));
                if (pcmSource.SampleRateHz <= ceiling)
                {
                    resolved = pcmSource.SampleRateHz;
                }
                else
                {
                    resolved = dac.HighestInFamily(sourceFamily, ceiling);
                }
                break;
            case PcmRate.DacMaximum:
                resolved = dac.HighestPcm(candidate => candidate <= ceiling);
                break;
            case PcmRate.FamilyMaximum:
                resolved = dac.HighestInFamily(sourceFamily, ceiling);
                break;
            default:
                resolved = ((PcmRate.Fixed)rate).Hz;
                break;
        }
        if (resolved is uint found && dac.Depths(found).Count > 0)
            return new RateOutcome(found, null);
        return new RateOutcome(null, new Issue(IssueCode.RateNotAccepted).At(kind, Field.Rate).For(source) with { RateHz = (rate as PcmRate.Fixed)?.Hz });
    }

    /// <summary>
    /// A PCM output at a declared rate and depth, dithered when it is narrower than 24 bits and a dither is chosen
    /// </summary>
    /// <param name="dac">The formats of the player</param>
    /// <param name="rateHz">The declared rate</param>
    /// <param name="bits">The declared depth</param>
    /// <param name="dither">The chosen dither</param>
    /// <param name="resampler">The rate conversions of the path</param>
    /// <returns>The decision</returns>
    private static Decision PcmDecision(Dac dac, uint rateHz, ushort bits, Dither dither, Resampler resampler)
    {
        Quantizer quantizer = bits < UnditheredBits && dither is not Dither.None
            ? new Quantizer.Dithered(bits, dither)
            : new Quantizer.None();
        AudioFormat.Pcm output = dac.PcmFormat(rateHz, bits) ?? throw new InvalidOperationException("rate and depth are declared");
        return new Decision(output, new Processing.Converted(rateHz, resampler, quantizer));
    }

    /// <summary>
    /// A DSD output at a declared rate. A PCM source of a player without a profile is resampled once, straight to the
    /// DSD rate; otherwise the signal passes through the DSD working rate, where the profile runs and where a DSD
    /// source is decimated at a lower cost than straight to the DSD rate.
    /// </summary>
    /// <param name="dac">The formats of the player</param>
    /// <param name="source">The source</param>
    /// <param name="profile">The profile of the player</param>
    /// <param name="rateHz">The declared DSD rate</param>
    /// <param name="modulator">The modulator</param>
    /// <param name="resampler">The rate conversions of the path</param>
    /// <returns>The decision</returns>
    private static Decision DsdDecision(Dac dac, Source source, AttachedProfile profile, uint rateHz, Modulator modulator, Resampler resampler)
    {
        AudioFormat.Dsd output = dac.DsdFormat(rateHz) ?? throw new InvalidOperationException("modulated rate is declared");
        uint workingRateHz = profile != AttachedProfile.None || source is Source.Dsd ? DsdWorkingRateHz : rateHz;
        return new Decision(output, new Processing.Converted(workingRateHz, resampler, new Quantizer.Sdm(rateHz, modulator)));
    }

    /// <summary>
    /// Every source the server announces, PCM first
    /// </summary>
    /// <returns>The sources</returns>
    private static IEnumerable<Source> Sources()
    {
        foreach (uint rate in SourceFormat.PcmRatesHz)
        {
            yield return new Source.Pcm(rate, null);
        }
        foreach (uint rate in SourceFormat.DsdRatesHz)
        {
            yield return new Source.Dsd(rate);
        }
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A rate family and its bases
    /// </summary>
    /// <param name="Family">The family, named by its common rate</param>
    /// <param name="Bases">The rates whose power-of-two multiples are in the family</param>
    private sealed record RateFamily(uint Family, uint[] Bases);

    /// <summary>
    /// The PCM output rate of a choice, or why it leads to none the player declares
    /// </summary>
    /// <param name="Rate">The rate; <see langword="null"/> when there is none</param>
    /// <param name="Issue">Why there is none</param>
    private sealed record RateOutcome(uint? Rate, Issue? Issue);

    #endregion
}
