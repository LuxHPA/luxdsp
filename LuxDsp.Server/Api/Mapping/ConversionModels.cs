// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Conversion;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The conversion of a player between the engine and the API models
/// </summary>
public static class ConversionModels
{
    #region Public methods

    /// <summary>
    /// Maps <paramref name="conversion"/> to its API model
    /// </summary>
    /// <param name="conversion">The value to map</param>
    /// <returns>The API model</returns>
    public static M.PlayerConversion ToModel(this PlayerConversion conversion) =>
        new M.PlayerConversion(conversion.BitPerfect, conversion.Mode switch
        {
            Mode.Automatic => new M.ConversionMode.Automatic(),
            Mode.PerSource perSource => new M.ConversionMode.PerSource(perSource.Pcm.ToModel(), perSource.Dsd.ToModel()),
            Mode.Opus opus => new M.ConversionMode.Opus(opus.BitrateKbps),
            _ => throw new InvalidOperationException("unknown conversion mode"),
        });

    /// <summary>
    /// Maps the API model <paramref name="conversion"/> to its engine value
    /// </summary>
    /// <param name="conversion">The value to map</param>
    /// <returns>The engine value</returns>
    public static PlayerConversion ToDomain(this M.PlayerConversion conversion) =>
        new PlayerConversion(conversion.BitPerfect, conversion.Mode switch
        {
            M.ConversionMode.Automatic => new Mode.Automatic(),
            M.ConversionMode.PerSource perSource => new Mode.PerSource(perSource.Pcm.ToDomain(), perSource.Dsd.ToDomain()),
            M.ConversionMode.Opus opus => new Mode.Opus(opus.BitrateKbps),
            _ => throw new InvalidOperationException("unknown conversion mode"),
        });

    /// <summary>
    /// Maps <paramref name="section"/> to its API model
    /// </summary>
    /// <param name="section">The value to map</param>
    /// <returns>The API model</returns>
    public static M.ConversionSection ToModel(this Section section) => section switch
    {
        Section.Pcm pcm => new M.ConversionSection.Pcm
        {
            Rate = pcm.Rate.ToModel(),
            RateLimitHz = pcm.RateLimitHz,
            Depth = pcm.Depth.ToModel(),
            Dither = pcm.Dither.ToModel(),
            Resampler = pcm.Resampler.ToModel(),
        },
        Section.Dsd dsd => new M.ConversionSection.Dsd(dsd.Rate.ToModel(), dsd.Modulator.ToModel(), dsd.Resampler.ToModel()),
        _ => throw new InvalidOperationException("unknown section"),
    };

    /// <summary>
    /// Maps the API model <paramref name="section"/> to its engine value
    /// </summary>
    /// <param name="section">The value to map</param>
    /// <returns>The engine value</returns>
    public static Section ToDomain(this M.ConversionSection section) => section switch
    {
        M.ConversionSection.Pcm pcm => new Section.Pcm
        {
            Rate = pcm.Rate.ToDomain(),
            RateLimitHz = pcm.RateLimitHz,
            Depth = pcm.Depth.ToDomain(),
            Dither = pcm.Dither.ToDomain(),
            Resampler = pcm.Resampler.ToDomain(),
        },
        M.ConversionSection.Dsd dsd => new Section.Dsd(dsd.Rate.ToDomain(), dsd.Modulator.ToDomain(), dsd.Resampler.ToDomain()),
        _ => throw new InvalidOperationException("unknown section"),
    };

    /// <summary>
    /// Maps <paramref name="rate"/> to its API model
    /// </summary>
    /// <param name="rate">The value to map</param>
    /// <returns>The API model</returns>
    public static M.PcmRate ToModel(this PcmRate rate) => rate switch
    {
        PcmRate.Source => new M.PcmRate.Source(),
        PcmRate.DacMaximum => new M.PcmRate.DacMaximum(),
        PcmRate.FamilyMaximum => new M.PcmRate.FamilyMaximum(),
        PcmRate.Fixed fixedRate => new M.PcmRate.Fixed(fixedRate.Hz),
        _ => throw new InvalidOperationException("unknown PCM rate"),
    };

    /// <summary>
    /// Maps the API model <paramref name="rate"/> to its engine value
    /// </summary>
    /// <param name="rate">The value to map</param>
    /// <returns>The engine value</returns>
    public static PcmRate ToDomain(this M.PcmRate rate) => rate switch
    {
        M.PcmRate.Source => new PcmRate.Source(),
        M.PcmRate.DacMaximum => new PcmRate.DacMaximum(),
        M.PcmRate.FamilyMaximum => new PcmRate.FamilyMaximum(),
        M.PcmRate.Fixed fixedRate => new PcmRate.Fixed(fixedRate.Hz),
        _ => throw new InvalidOperationException("unknown PCM rate"),
    };

    /// <summary>
    /// Maps <paramref name="rate"/> to its API model
    /// </summary>
    /// <param name="rate">The value to map</param>
    /// <returns>The API model</returns>
    public static M.DsdRate ToModel(this DsdRate rate) => rate switch
    {
        DsdRate.Source => new M.DsdRate.Source(),
        DsdRate.DacMaximum => new M.DsdRate.DacMaximum(),
        DsdRate.Fixed fixedRate => new M.DsdRate.Fixed(fixedRate.Hz),
        _ => throw new InvalidOperationException("unknown DSD rate"),
    };

    /// <summary>
    /// Maps the API model <paramref name="rate"/> to its engine value
    /// </summary>
    /// <param name="rate">The value to map</param>
    /// <returns>The engine value</returns>
    public static DsdRate ToDomain(this M.DsdRate rate) => rate switch
    {
        M.DsdRate.Source => new DsdRate.Source(),
        M.DsdRate.DacMaximum => new DsdRate.DacMaximum(),
        M.DsdRate.Fixed fixedRate => new DsdRate.Fixed(fixedRate.Hz),
        _ => throw new InvalidOperationException("unknown DSD rate"),
    };

    /// <summary>
    /// Maps <paramref name="depth"/> to its API model
    /// </summary>
    /// <param name="depth">The value to map</param>
    /// <returns>The API model</returns>
    public static M.Depth ToModel(this Depth depth) => depth switch
    {
        Depth.Fixed fixedDepth => new M.Depth.Fixed(fixedDepth.Bits),
        _ => new M.Depth.Automatic(),
    };

    /// <summary>
    /// Maps the API model <paramref name="depth"/> to its engine value
    /// </summary>
    /// <param name="depth">The value to map</param>
    /// <returns>The engine value</returns>
    public static Depth ToDomain(this M.Depth depth) => depth switch
    {
        M.Depth.Fixed fixedDepth => new Depth.Fixed(fixedDepth.Bits),
        _ => new Depth.Automatic(),
    };

    /// <summary>
    /// Maps <paramref name="dither"/> to its API model
    /// </summary>
    /// <param name="dither">The value to map</param>
    /// <returns>The API model</returns>
    public static M.Dither ToModel(this Dither dither) => (dither switch
    {
        Dither.None => (M.Dither)new M.Dither.None(),
        Dither.Tpdf => new M.Dither.Tpdf(),
        Dither.SlopedTpdf => new M.Dither.SlopedTpdf(),
        Dither.NoiseShaping shaping => new M.Dither.NoiseShaping(EnumModels.Map<ShapingFilter, M.ShapingFilter>(shaping.Filter)),
        _ => throw new InvalidOperationException("unknown dither"),
    }) with { WhenNeeded = dither.WhenNeeded };

    /// <summary>
    /// Maps the API model <paramref name="dither"/> to its engine value
    /// </summary>
    /// <param name="dither">The value to map</param>
    /// <returns>The engine value</returns>
    public static Dither ToDomain(this M.Dither dither) => (dither switch
    {
        M.Dither.None => (Dither)new Dither.None(),
        M.Dither.Tpdf => new Dither.Tpdf(),
        M.Dither.SlopedTpdf => new Dither.SlopedTpdf(),
        M.Dither.NoiseShaping shaping => new Dither.NoiseShaping(EnumModels.Map<M.ShapingFilter, ShapingFilter>(shaping.Filter)),
        _ => throw new InvalidOperationException("unknown dither"),
    }) with { WhenNeeded = dither.WhenNeeded };

    /// <summary>
    /// Maps <paramref name="resampler"/> to its API model
    /// </summary>
    /// <param name="resampler">The value to map</param>
    /// <returns>The API model</returns>
    public static M.Resampler ToModel(this Resampler resampler) =>
        new M.Resampler(EnumModels.Map<Quality, M.Quality>(resampler.Quality), EnumModels.Map<Phase, M.Phase>(resampler.Phase));

    /// <summary>
    /// Maps the API model <paramref name="resampler"/> to its engine value
    /// </summary>
    /// <param name="resampler">The value to map</param>
    /// <returns>The engine value</returns>
    public static Resampler ToDomain(this M.Resampler resampler) =>
        new Resampler(EnumModels.Map<M.Quality, Quality>(resampler.Quality), EnumModels.Map<M.Phase, Phase>(resampler.Phase));

    /// <summary>
    /// Maps <paramref name="modulator"/> to its API model
    /// </summary>
    /// <param name="modulator">The value to map</param>
    /// <returns>The API model</returns>
    public static M.Modulator ToModel(this Modulator modulator) => new M.Modulator()
    {
        Kind = EnumModels.Map<ModulatorKind, M.ModulatorKind>(modulator.Kind),
        Filter = EnumModels.Map<SdmFilter, M.SdmFilter>(modulator.Filter),
        Trellis = modulator.Trellis?.ToModel(),
    };

    /// <summary>
    /// Maps the API model <paramref name="modulator"/> to its engine value
    /// </summary>
    /// <param name="modulator">The value to map</param>
    /// <returns>The engine value</returns>
    public static Modulator ToDomain(this M.Modulator modulator) => new Modulator()
    {
        Kind = EnumModels.Map<M.ModulatorKind, ModulatorKind>(modulator.Kind),
        Filter = EnumModels.Map<M.SdmFilter, SdmFilter>(modulator.Filter),
        Trellis = modulator.Trellis is M.Trellis trellis ? new Trellis(trellis.Order, trellis.Paths, trellis.Latency) : null,
    };

    /// <summary>
    /// Maps <paramref name="trellis"/> to its API model
    /// </summary>
    /// <param name="trellis">The value to map</param>
    /// <returns>The API model</returns>
    public static M.Trellis ToModel(this Trellis trellis) => new M.Trellis(trellis.Order, trellis.Paths, trellis.Latency);

    /// <summary>
    /// Maps <paramref name="view"/> to its API model
    /// </summary>
    /// <param name="view">The value to map</param>
    /// <returns>The API model</returns>
    public static M.ConversionView ToModel(this ConversionView view) =>
        new M.ConversionView(view.PlayerId, view.Conversion.ToModel(), view.Connected, view.Options?.ToModel(), view.Issues.ToModels());

    /// <summary>
    /// Maps <paramref name="options"/> to its API model
    /// </summary>
    /// <param name="options">The value to map</param>
    /// <returns>The API model</returns>
    public static M.ConversionOptions ToModel(this ConversionOptions options) =>
        new M.ConversionOptions(
            options.Pcm.ToModel(),
            options.Dsd.ToModel(),
            [.. options.Phases.Select(EnumModels.Map<Phase, M.Phase>)],
            [.. options.SdmFilters.Select(EnumModels.Map<SdmFilter, M.SdmFilter>)],
            new M.TrellisRanges(options.Trellis.Default.ToModel(), options.Trellis.Order, options.Trellis.Paths, options.Trellis.Latency),
            options.Opus);

    /// <summary>
    /// Maps <paramref name="options"/> to its API model
    /// </summary>
    /// <param name="options">The value to map</param>
    /// <returns>The API model</returns>
    public static M.SectionOptions ToModel(this SectionOptions options) =>
        new M.SectionOptions(
            new M.SectionDefaults(options.Defaults.Pcm?.ToModel(), options.Defaults.Dsd?.ToModel()),
            [.. options.Rates.Select(ToModel)],
            options.RateLimitsHz,
            [.. options.Depths.Select(ToModel)],
            [.. options.Dithers.Select(ToModel)],
            [.. options.DsdRates.Select(ToModel)],
            [.. options.Modulators.Select(EnumModels.Map<ModulatorKind, M.ModulatorKind>)],
            [.. options.Qualities.Select(EnumModels.Map<Quality, M.Quality>)]);

    /// <summary>
    /// Maps <paramref name="issue"/> to its API model
    /// </summary>
    /// <param name="issue">The value to map</param>
    /// <returns>The API model</returns>
    public static M.ConversionIssue ToModel(this Issue issue) =>
        new M.ConversionIssue(
            EnumModels.Map<IssueCode, M.IssueCode>(issue.Code),
            issue.Section is SourceKind section ? EnumModels.Map<SourceKind, M.SourceKind>(section) : null,
            issue.Field is Field field ? EnumModels.Map<Field, M.IssueField>(field) : null,
            [.. issue.SourceRatesHz],
            issue.RateHz,
            issue.Bits,
            issue.Filter is ShapingFilter filter ? EnumModels.Map<ShapingFilter, M.ShapingFilter>(filter) : null,
            [.. issue.FilterRatesHz],
            issue.Impulse,
            issue.Effect,
            issue.DsdCause is DsdCause cause ? EnumModels.Map<DsdCause, M.DsdCause>(cause) : null);

    /// <summary>
    /// Maps <paramref name="issues"/> to the API models of the issues
    /// </summary>
    /// <param name="issues">The value to map</param>
    /// <returns>The API models</returns>
    public static List<M.ConversionIssue> ToModels(this IEnumerable<Issue> issues) => [.. issues.Select(ToModel)];

    #endregion
}
