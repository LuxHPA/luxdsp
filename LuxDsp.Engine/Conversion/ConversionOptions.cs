// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol.Messages;

namespace LuxDsp.Engine.Conversion;

/// <summary>
/// The choices the output dialog offers for a draft conversion on a player
/// </summary>
/// <param name="Pcm">Choices for the settings of PCM sources</param>
/// <param name="Dsd">Choices for the settings of DSD sources</param>
/// <param name="Phases">Every resampler phase</param>
/// <param name="SdmFilters">Every filter of <c>sdm</c></param>
/// <param name="Trellis">The trellis defaults and ranges</param>
/// <param name="Opus">
/// The bit rates of an Opus output, ascending; <see langword="null"/> when the player does not declare Opus
/// </param>
public sealed record ConversionOptions(
    SectionOptions Pcm,
    SectionOptions Dsd,
    IReadOnlyList<Phase> Phases,
    IReadOnlyList<SdmFilter> SdmFilters,
    TrellisRanges Trellis,
    IReadOnlyList<uint>? Opus);

/// <summary>
/// The choices for the settings of one source kind
/// </summary>
/// <param name="Defaults">Valid settings to start from for each output kind</param>
/// <param name="Rates">PCM rates valid for the source kind</param>
/// <param name="RateLimitsHz">
/// Ceilings valid with the draft rate, <see langword="null"/> for none, from the highest; empty with a fixed rate
/// </param>
/// <param name="Depths">Depths valid with the draft rate and ceiling</param>
/// <param name="Dithers">Dithers valid with the draft rate, ceiling and depth; empty when every output has 24 bits or more</param>
/// <param name="DsdRates">DSD rates valid for the source kind</param>
/// <param name="Modulators">Modulators valid with the backend</param>
/// <param name="Qualities">The resampler qualities the chains run for the source kind</param>
public sealed record SectionOptions(
    Defaults Defaults,
    IReadOnlyList<PcmRate> Rates,
    IReadOnlyList<uint?> RateLimitsHz,
    IReadOnlyList<Depth> Depths,
    IReadOnlyList<Dither> Dithers,
    IReadOnlyList<DsdRate> DsdRates,
    IReadOnlyList<ModulatorKind> Modulators,
    IReadOnlyList<Quality> Qualities);

/// <summary>
/// A valid starting section for each output kind
/// </summary>
/// <param name="Pcm">The starting PCM section; <see langword="null"/> when the player cannot take PCM</param>
/// <param name="Dsd">The starting DSD section; <see langword="null"/> when the player cannot take DSD</param>
public sealed record Defaults(Section? Pcm, Section? Dsd);

/// <summary>
/// The trellis defaults and inclusive ranges, each as its lowest and highest value
/// </summary>
/// <param name="Default">The values the SoX fork uses when a search is asked without them</param>
/// <param name="Order">The range of the order</param>
/// <param name="Paths">The range of the paths</param>
/// <param name="Latency">The range of the latency</param>
public sealed record TrellisRanges(Trellis Default, IReadOnlyList<uint> Order, IReadOnlyList<uint> Paths, IReadOnlyList<uint> Latency);

/// <summary>
/// The choices the output dialog offers
/// </summary>
internal static partial class Conversions
{
    #region Static fields

    /// <summary>
    /// Every resampler phase, in the order the options list them
    /// </summary>
    private static readonly Phase[] s_phases = [Phase.Linear, Phase.Intermediate, Phase.Minimum];

    /// <summary>
    /// Every modulator, in the order the options list them
    /// </summary>
    private static readonly ModulatorKind[] s_modulatorKinds = [ModulatorKind.Sdm, ModulatorKind.SdmVulkan];

    /// <summary>
    /// Every filter of <c>sdm</c>, in the order the options list them
    /// </summary>
    private static readonly SdmFilter[] s_sdmFilters =
    [
        SdmFilter.Default,
        SdmFilter.Sdm4,
        SdmFilter.Sdm5,
        SdmFilter.Sdm6,
        SdmFilter.Sdm7,
        SdmFilter.Sdm8,
        SdmFilter.Clans4,
        SdmFilter.Clans5,
        SdmFilter.Clans6,
        SdmFilter.Clans7,
        SdmFilter.Clans8,
    ];

    /// <summary>
    /// Every noise-shaping filter, in the order the options list them
    /// </summary>
    private static readonly ShapingFilter[] s_shapingFilters =
    [
        ShapingFilter.Lipshitz,
        ShapingFilter.FWeighted,
        ShapingFilter.ModifiedEWeighted,
        ShapingFilter.ImprovedEWeighted,
        ShapingFilter.Gesemann,
        ShapingFilter.Shibata,
        ShapingFilter.LowShibata,
        ShapingFilter.HighShibata,
        ShapingFilter.ShibataA0,
        ShapingFilter.ShibataA1,
        ShapingFilter.ShibataA2,
        ShapingFilter.ShibataA3,
        ShapingFilter.ShibataA4,
        ShapingFilter.ShibataA5,
        ShapingFilter.ShibataA6,
        ShapingFilter.ShibataB0,
        ShapingFilter.ShibataB1,
        ShapingFilter.ShibataB2,
        ShapingFilter.ShibataB3,
        ShapingFilter.ShibataB4,
        ShapingFilter.ShibataB5,
        ShapingFilter.ShibataB6,
    ];

    #endregion

    #region Public methods

    /// <summary>
    /// The choices <paramref name="draft"/> offers on a player with <paramref name="capabilities"/> and the chains on
    /// <paramref name="backend"/>. Each choice is checked by putting it into the draft and running the validation
    /// used on save, so the rules live in one place.
    /// </summary>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="draft">The conversion being edited</param>
    /// <param name="backend">Where the chains run</param>
    /// <returns>The valid choices</returns>
    public static ConversionOptions Options(Capabilities capabilities, PlayerConversion draft, ChainBackend backend)
    {
        return new ConversionOptions(
            SectionOptionsFor(capabilities, draft, SourceKind.Pcm, backend),
            SectionOptionsFor(capabilities, draft, SourceKind.Dsd, backend),
            s_phases,
            s_sdmFilters,
            new TrellisRanges(
                Trellis.Default,
                [Trellis.MinOrder, Trellis.MaxOrder],
                [Trellis.MinPaths, Trellis.MaxPaths],
                [Trellis.MinLatency, Trellis.MaxLatency]),
            new Dac(capabilities).Opus is null
                ? null
                : [.. OpusBitratesKbps.Where(kbps => Validate(new PlayerConversion(false, new Mode.Opus(kbps)), capabilities, backend).Count == 0)]);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The choices for the settings of sources of <paramref name="kind"/>, from the section <paramref name="draft"/> holds for them
    /// </summary>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="draft">The conversion being edited</param>
    /// <param name="kind">The kind of the sources</param>
    /// <param name="backend">Where the chains run</param>
    /// <returns>The valid choices of the section</returns>
    private static SectionOptions SectionOptionsFor(Capabilities capabilities, PlayerConversion draft, SourceKind kind, ChainBackend backend)
    {
        List<DsdRate> dsdRates = DsdRates(capabilities, kind, Modulator.Default, backend);

        // The default PCM section: the first valid rate with its first ceiling, automatic depth, and TPDF where dither applies
        Section.Pcm? defaultPcm = null;
        List<PcmRate> pcmRates = PcmRates(capabilities, kind, backend);
        if (pcmRates.Count > 0)
        {
            PcmRate rate = pcmRates[0];
            List<uint?> limits = RateLimits(capabilities, kind, rate, backend);
            uint? limit = limits.Count > 0 ? limits[0] : null;
            Dither dither = Dithers(capabilities, kind, rate, limit, new Depth.Automatic(), backend).Count == 0
                ? new Dither.None()
                : new Dither.Tpdf();
            defaultPcm = PcmSection(rate, limit, new Depth.Automatic(), dither, backend);
        }
        Defaults defaults = new Defaults(
            defaultPcm,
            dsdRates.Count > 0 ? new Section.Dsd(dsdRates[0], Modulator.Default, backend.DefaultResampler) : null);
        Section? current = null;
        if (draft.Mode is Mode.PerSource perSource)
            current = kind == SourceKind.Pcm ? perSource.Pcm : perSource.Dsd;
        return SectionOptionsOf(capabilities, kind, current, defaults, backend);
    }

    /// <summary>
    /// Whether <paramref name="section"/> plays every announced source of <paramref name="kind"/>
    /// </summary>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="kind">The kind of the sources</param>
    /// <param name="section">The output section</param>
    /// <param name="backend">Where the chains run</param>
    /// <returns>Whether the section has no issues</returns>
    private static bool Valid(Capabilities capabilities, SourceKind kind, Section section, ChainBackend backend) =>
        SectionIssues(capabilities, kind, section, backend).Count == 0;

    /// <summary>
    /// A PCM section with the default resampler of <paramref name="backend"/>
    /// </summary>
    /// <param name="rate">The rate choice</param>
    /// <param name="rateLimitHz">The highest rate allowed; <see langword="null"/> without a limit</param>
    /// <param name="depth">The depth choice</param>
    /// <param name="dither">The dither</param>
    /// <param name="backend">Where the chains run</param>
    /// <returns>The section</returns>
    private static Section.Pcm PcmSection(PcmRate rate, uint? rateLimitHz, Depth depth, Dither dither, ChainBackend backend) =>
        new Section.Pcm { Rate = rate, RateLimitHz = rateLimitHz, Depth = depth, Dither = dither, Resampler = backend.DefaultResampler };

    /// <summary>
    /// Ceilings that make <paramref name="rate"/> valid, <see langword="null"/> first
    /// </summary>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="kind">The kind of the sources</param>
    /// <param name="rate">The rate choice</param>
    /// <param name="backend">Where the chains run</param>
    /// <returns>The ceilings, <see langword="null"/> first and then descending; empty for a fixed rate</returns>
    private static List<uint?> RateLimits(Capabilities capabilities, SourceKind kind, PcmRate rate, ChainBackend backend)
    {
        List<uint?> limits = new List<uint?>();
        if (rate is PcmRate.Fixed)
            return limits;
        List<uint?> candidates = [null, .. new Dac(capabilities).PcmRates().Reverse().Select(hz => (uint?)hz)];
        foreach (uint? limit in candidates)
        {
            if (Valid(capabilities, kind, PcmSection(rate, limit, new Depth.Automatic(), new Dither.None(), backend), backend))
                limits.Add(limit);
        }
        return limits;
    }

    /// <summary>
    /// Rates valid with no ceiling or with one
    /// </summary>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="kind">The kind of the sources</param>
    /// <param name="backend">Where the chains run</param>
    /// <returns>The rate choices</returns>
    private static List<PcmRate> PcmRates(Capabilities capabilities, SourceKind kind, ChainBackend backend)
    {
        List<PcmRate> candidates = new List<PcmRate>();
        if (kind == SourceKind.Pcm)
            candidates.Add(new PcmRate.Source());
        candidates.Add(new PcmRate.FamilyMaximum());
        candidates.Add(new PcmRate.DacMaximum());
        candidates.AddRange(new Dac(capabilities).PcmRates().Select(hz => new PcmRate.Fixed(hz)));
        return candidates.FindAll(rate => rate is PcmRate.Fixed
            ? Valid(capabilities, kind, PcmSection(rate, null, new Depth.Automatic(), new Dither.None(), backend), backend)
            : RateLimits(capabilities, kind, rate, backend).Count > 0);
    }

    /// <summary>
    /// DSD rates valid with <paramref name="modulator"/>
    /// </summary>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="kind">The kind of the sources</param>
    /// <param name="modulator">The modulator</param>
    /// <param name="backend">Where the chains run</param>
    /// <returns>The rate choices</returns>
    private static List<DsdRate> DsdRates(Capabilities capabilities, SourceKind kind, Modulator modulator, ChainBackend backend)
    {
        List<DsdRate> candidates = new List<DsdRate>();
        if (kind == SourceKind.Dsd)
            candidates.Add(new DsdRate.Source());
        candidates.Add(new DsdRate.DacMaximum());
        candidates.AddRange(new Dac(capabilities).ModulatedRates().Select(hz => new DsdRate.Fixed(hz)));
        return candidates.FindAll(rate => Valid(capabilities, kind, new Section.Dsd(rate, modulator, backend.DefaultResampler), backend));
    }

    /// <summary>
    /// Dithers valid with the rate, ceiling and depth; none when no output there is narrower than 24 bits
    /// </summary>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="kind">The kind of the sources</param>
    /// <param name="rate">The rate choice</param>
    /// <param name="limit">The highest rate allowed; <see langword="null"/> without a limit</param>
    /// <param name="depth">The depth choice</param>
    /// <param name="backend">Where the chains run</param>
    /// <returns>The dithers</returns>
    private static List<Dither> Dithers(
        Capabilities capabilities,
        SourceKind kind,
        PcmRate rate,
        uint? limit,
        Depth depth,
        ChainBackend backend)
    {
        if (!Valid(capabilities, kind, PcmSection(rate, limit, depth, new Dither.Tpdf(), backend), backend))
            return [];
        List<Dither> candidates =
        [
            new Dither.None(),
            new Dither.Tpdf(),
            new Dither.SlopedTpdf(),
            .. s_shapingFilters.Select(filter => new Dither.NoiseShaping(filter)),
        ];
        return candidates.FindAll(dither => Valid(capabilities, kind, PcmSection(rate, limit, depth, dither, backend), backend));
    }

    /// <summary>
    /// The choices of one section, the dependent ones following the draft section or, without one, the default PCM section
    /// </summary>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="kind">The kind of the sources</param>
    /// <param name="current">The section the draft holds for <paramref name="kind"/>; <see langword="null"/> when it holds none</param>
    /// <param name="defaults">The default sections</param>
    /// <param name="backend">Where the chains run</param>
    /// <returns>The valid choices of the section</returns>
    private static SectionOptions SectionOptionsOf(
        Capabilities capabilities,
        SourceKind kind,
        Section? current,
        Defaults defaults,
        ChainBackend backend)
    {
        List<ModulatorKind> modulators = [.. s_modulatorKinds.Where(modulator =>
            DsdRates(capabilities, kind, Modulator.Default with { Kind = modulator }, backend).Count > 0)];
        current ??= defaults.Pcm;
        List<DsdRate> dsdRates = DsdRates(
            capabilities,
            kind,
            current is Section.Dsd dsd ? dsd.Modulator : Modulator.Default,
            backend);
        if (current is not Section.Pcm pcm)
        {
            return new SectionOptions(
                defaults,
                PcmRates(capabilities, kind, backend),
                [],
                [],
                [],
                dsdRates,
                modulators,
                backend.QualitiesFor(kind));
        }
        // Every depth the player declares for integer PCM, whatever the channels
        SortedSet<ushort> declared = new SortedSet<ushort>();
        foreach (AudioFormat format in capabilities.Formats)
        {
            if (format is AudioFormat.Pcm integer && integer.SampleType == PcmSampleType.SignedInteger)
                declared.Add(integer.ValidBits);
        }
        List<Depth> depths = [new Depth.Automatic(), .. declared.Select(bits => new Depth.Fixed(bits))];
        return new SectionOptions(
            defaults,
            PcmRates(capabilities, kind, backend),
            RateLimits(capabilities, kind, pcm.Rate, backend),
            depths.FindAll(depth =>
                Valid(capabilities, kind, PcmSection(pcm.Rate, pcm.RateLimitHz, depth, new Dither.None(), backend), backend)),
            Dithers(capabilities, kind, pcm.Rate, pcm.RateLimitHz, pcm.Depth, backend),
            dsdRates,
            modulators,
            backend.QualitiesFor(kind));
    }

    #endregion
}
