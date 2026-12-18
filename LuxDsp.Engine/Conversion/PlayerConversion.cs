// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Common.Converters;
using System.Globalization;
using System.Text.Json.Serialization;

namespace LuxDsp.Engine.Conversion;

/// <summary>
/// The conversion settings saved for a player
/// </summary>
/// <param name="BitPerfect">Samples reach the player unchanged; no profile applies</param>
/// <param name="Mode">What happens when <paramref name="BitPerfect"/> is off</param>
public sealed record PlayerConversion(bool BitPerfect, Mode Mode)
{
    /// <summary>
    /// The settings of a player nobody configured: the server picks the output for each source
    /// </summary>
    public static PlayerConversion Default { get; } = new PlayerConversion(false, new Mode.Automatic());
}

/// <summary>
/// How the output is chosen when the conversion is not bit-perfect
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Automatic), "automatic")]
[JsonDerivedType(typeof(PerSource), "per_source")]
[JsonDerivedType(typeof(Opus), "opus")]
public abstract record Mode
{
    /// <summary>
    /// The server picks the output for each source
    /// </summary>
    public sealed record Automatic : Mode;

    /// <summary>
    /// One section of settings for PCM sources and one for DSD sources
    /// </summary>
    /// <param name="Pcm">The output of PCM sources</param>
    /// <param name="Dsd">The output of DSD sources</param>
    public sealed record PerSource(Section Pcm, Section Dsd) : Mode;

    /// <summary>
    /// Every source encoded to Opus at 48 kHz, in variable bit rate
    /// </summary>
    /// <param name="BitrateKbps">The bit rate the encoder aims at, one of <see cref="Conversions.OpusBitratesKbps"/></param>
    public sealed record Opus(uint BitrateKbps) : Mode;
}

/// <summary>
/// The output for one kind of source
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "output")]
[JsonDerivedType(typeof(Pcm), "pcm")]
[JsonDerivedType(typeof(Dsd), "dsd")]
public abstract record Section
{
    /// <summary>
    /// A PCM output
    /// </summary>
    public sealed record Pcm : Section
    {
        /// <summary>
        /// The output rate
        /// </summary>
        public required PcmRate Rate { get; init; }

        /// <summary>
        /// Highest rate the choice may reach; not used with a fixed rate
        /// </summary>
        public uint? RateLimitHz { get; init; }

        /// <summary>
        /// The output depth
        /// </summary>
        public required Depth Depth { get; init; }

        /// <summary>
        /// The dither of an integer output narrower than 24 bits
        /// </summary>
        public required Dither Dither { get; init; }

        /// <summary>
        /// The rate conversion to the working rate
        /// </summary>
        public required Resampler Resampler { get; init; }
    }

    /// <summary>
    /// A DSD output, produced by the modulator
    /// </summary>
    /// <param name="Rate">The output rate</param>
    /// <param name="Modulator">The modulator that produces it</param>
    /// <param name="Resampler">The rate conversions to the working rate and to the modulator</param>
    public sealed record Dsd(DsdRate Rate, Modulator Modulator, Resampler Resampler) : Section;
}

/// <summary>
/// The rate of a PCM output
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Source), "source")]
[JsonDerivedType(typeof(DacMaximum), "dac_maximum")]
[JsonDerivedType(typeof(FamilyMaximum), "family_maximum")]
[JsonDerivedType(typeof(Fixed), "fixed")]
public abstract record PcmRate
{
    /// <summary>
    /// The rate of the source; only for PCM sources
    /// </summary>
    public sealed record Source : PcmRate;

    /// <summary>
    /// The highest rate the player declares
    /// </summary>
    public sealed record DacMaximum : PcmRate;

    /// <summary>
    /// The highest rate of the source family (44.1 kHz for DSD)
    /// </summary>
    public sealed record FamilyMaximum : PcmRate;

    /// <summary>
    /// One rate
    /// </summary>
    /// <param name="Hz">The rate</param>
    public sealed record Fixed(uint Hz) : PcmRate;
}

/// <summary>
/// The rate of a DSD output
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Source), "source")]
[JsonDerivedType(typeof(DacMaximum), "dac_maximum")]
[JsonDerivedType(typeof(Fixed), "fixed")]
public abstract record DsdRate
{
    /// <summary>
    /// The rate of the source; only for DSD sources
    /// </summary>
    public sealed record Source : DsdRate;

    /// <summary>
    /// The highest DSD rate the player declares
    /// </summary>
    public sealed record DacMaximum : DsdRate;

    /// <summary>
    /// One rate
    /// </summary>
    /// <param name="Hz">The rate</param>
    public sealed record Fixed(uint Hz) : DsdRate;
}

/// <summary>
/// The depth of a PCM output
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Automatic), "automatic")]
[JsonDerivedType(typeof(Fixed), "fixed")]
public abstract record Depth
{
    /// <summary>
    /// The highest the player declares at the output rate
    /// </summary>
    public sealed record Automatic : Depth;

    /// <summary>
    /// One depth
    /// </summary>
    /// <param name="Bits">The valid bits</param>
    public sealed record Fixed(ushort Bits) : Depth;
}

/// <summary>
/// Dither applied when the output is integer PCM
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(None), "none")]
[JsonDerivedType(typeof(Tpdf), "tpdf")]
[JsonDerivedType(typeof(SlopedTpdf), "sloped_tpdf")]
[JsonDerivedType(typeof(NoiseShaping), "noise_shaping")]
public abstract record Dither
{
    #region Internal methods

    /// <summary>
    /// The final <c>dither</c> effect at <paramref name="bits"/>; <see langword="null"/> without dither
    /// </summary>
    /// <param name="bits">The output depth, in bits</param>
    /// <returns>The effect and its arguments; <see langword="null"/> without dither</returns>
    internal List<string>? Effect(ushort bits)
    {
        List<string> effect;
        switch (this)
        {
            case Tpdf:
                effect = ["dither"];
                break;
            case SlopedTpdf:
                effect = ["dither", "-S"];
                break;
            case NoiseShaping shaping:
                effect = ["dither", "-f", SnakeCaseEnumConverter<ShapingFilter>.Name(shaping.Filter)];
                break;
            default:
                return null;
        }
        if (this.WhenNeeded)
            effect.Add("-a");
        effect.Add("-p");
        effect.Add(bits.ToString(CultureInfo.InvariantCulture));
        return effect;
    }

    #endregion

    #region Properties

    /// <summary>
    /// <c>dither -a</c>: the dither runs only where the samples need it, such as the fades of a source dithered
    /// already
    /// </summary>
    public bool WhenNeeded { get; init; }

    #endregion

    #region Nested classes

    /// <summary>
    /// No dither: the samples are rounded
    /// </summary>
    public sealed record None : Dither;

    /// <summary>
    /// Triangular dither with a flat spectrum
    /// </summary>
    public sealed record Tpdf : Dither;

    /// <summary>
    /// Triangular dither tilted towards the high frequencies
    /// </summary>
    public sealed record SlopedTpdf : Dither;

    /// <summary>
    /// Dither with its noise shaped by a filter
    /// </summary>
    /// <param name="Filter">The shaping filter</param>
    public sealed record NoiseShaping(ShapingFilter Filter) : Dither;

    #endregion
}

/// <summary>
/// A noise-shaping filter of the SoX fork, named as its <c>dither -f</c> option names it
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<ShapingFilter>))]
public enum ShapingFilter
{
    /// <summary>
    /// Lipshitz, designed for 44.1 kHz
    /// </summary>
    [JsonStringEnumMemberName("lipshitz")]
    Lipshitz,

    /// <summary>
    /// F-weighted, designed for 46 kHz
    /// </summary>
    [JsonStringEnumMemberName("f-weighted")]
    FWeighted,

    /// <summary>
    /// Modified E-weighted, designed for 46 kHz
    /// </summary>
    [JsonStringEnumMemberName("modified-e-weighted")]
    ModifiedEWeighted,

    /// <summary>
    /// Improved E-weighted, designed for 46 kHz
    /// </summary>
    [JsonStringEnumMemberName("improved-e-weighted")]
    ImprovedEWeighted,

    /// <summary>
    /// Gesemann, designed for 44.1 and 48 kHz
    /// </summary>
    [JsonStringEnumMemberName("gesemann")]
    Gesemann,

    /// <summary>
    /// Shibata, designed for 8, 11.025, 16, 22.05, 32, 37.8, 44.1 and 48 kHz
    /// </summary>
    [JsonStringEnumMemberName("shibata")]
    Shibata,

    /// <summary>
    /// Low Shibata, designed for 44.1 and 48 kHz
    /// </summary>
    [JsonStringEnumMemberName("low-shibata")]
    LowShibata,

    /// <summary>
    /// High Shibata, designed for 44.1 kHz
    /// </summary>
    [JsonStringEnumMemberName("high-shibata")]
    HighShibata,

    /// <summary>
    /// Shibata A0 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-A0")]
    ShibataA0,

    /// <summary>
    /// Shibata A1 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-A1")]
    ShibataA1,

    /// <summary>
    /// Shibata A2 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-A2")]
    ShibataA2,

    /// <summary>
    /// Shibata A3 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-A3")]
    ShibataA3,

    /// <summary>
    /// Shibata A4 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-A4")]
    ShibataA4,

    /// <summary>
    /// Shibata A5 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-A5")]
    ShibataA5,

    /// <summary>
    /// Shibata A6 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-A6")]
    ShibataA6,

    /// <summary>
    /// Shibata B0 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-B0")]
    ShibataB0,

    /// <summary>
    /// Shibata B1 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-B1")]
    ShibataB1,

    /// <summary>
    /// Shibata B2 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-B2")]
    ShibataB2,

    /// <summary>
    /// Shibata B3 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-B3")]
    ShibataB3,

    /// <summary>
    /// Shibata B4 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-B4")]
    ShibataB4,

    /// <summary>
    /// Shibata B5 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-B5")]
    ShibataB5,

    /// <summary>
    /// Shibata B6 from SSRC
    /// </summary>
    [JsonStringEnumMemberName("shibata-B6")]
    ShibataB6,
}

/// <summary>
/// Settings of the SoX <c>rate</c> effect
/// </summary>
/// <param name="Quality">The filter quality</param>
/// <param name="Phase">The filter phase response</param>
public sealed record Resampler(Quality Quality, Phase Phase)
{
    #region Internal methods

    /// <summary>
    /// The <c>rate</c> effect to <paramref name="rateHz"/>
    /// </summary>
    /// <param name="rateHz">The output rate</param>
    /// <returns>The effect and its arguments</returns>
    internal List<string> Effect(uint rateHz)
    {
        List<string> effect =
        [
            "rate",
            this.Quality switch
            {
                Quality.Quick => "-q",
                Quality.Low => "-l",
                Quality.Medium => "-m",
                Quality.Generic => "-g",
                Quality.High => "-h",
                Quality.Extreme => "-e",
                Quality.VeryHigh => "-v",
                Quality.Ultra => "-u",
                Quality.Float => "-x",
                _ => "-z",
            },
        ];
        switch (this.Phase)
        {
            case Phase.Intermediate:
                effect.Add("-I");
                break;
            case Phase.Minimum:
                effect.Add("-M");
                break;
        }
        effect.Add(rateHz.ToString(CultureInfo.InvariantCulture));
        return effect;
    }

    #endregion
}

/// <summary>
/// The quality of the <c>rate</c> filter, named as the sox_ng2 <c>rate</c> usage names it, with the rejection that usage
/// lists. The rejection SoX designs is the bit accuracy times 6.02 dB: 276.9 dB for the 46 bits of <c>rate -x</c>
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<Quality>))]
public enum Quality
{
    /// <summary>
    /// <c>rate -q</c>, about 30 dB rejection at a quarter of the rate; linear phase only, PCM input only
    /// </summary>
    Quick,

    /// <summary>
    /// <c>rate -l</c>, 100 dB rejection, 80% bandwidth; linear phase only
    /// </summary>
    Low,

    /// <summary>
    /// <c>rate -m</c>, 100 dB rejection
    /// </summary>
    Medium,

    /// <summary>
    /// <c>rate -g</c>, 100 dB rejection, 16 bits
    /// </summary>
    Generic,

    /// <summary>
    /// <c>rate -h</c>, 125 dB rejection, 20 bits
    /// </summary>
    High,

    /// <summary>
    /// <c>rate -e</c>, 150 dB rejection, 24 bits
    /// </summary>
    Extreme,

    /// <summary>
    /// <c>rate -v</c>, 175 dB rejection, 28 bits
    /// </summary>
    VeryHigh,

    /// <summary>
    /// <c>rate -u</c>, 200 dB rejection, 32 bits
    /// </summary>
    Ultra,

    /// <summary>
    /// <c>rate -x</c>, 275 dB rejection, 46 bits
    /// </summary>
    Float,

    /// <summary>
    /// <c>rate -z</c>, 578 dB rejection, 96 bits; double-double arithmetic
    /// </summary>
    [JsonStringEnumMemberName("dd")]
    DoubleDouble,
}

/// <summary>
/// The phase response of the <c>rate</c> filter
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<Phase>))]
public enum Phase
{
    /// <summary>
    /// Linear phase, the default of <c>rate</c>
    /// </summary>
    Linear,

    /// <summary>
    /// <c>rate -I</c>
    /// </summary>
    Intermediate,

    /// <summary>
    /// <c>rate -M</c>
    /// </summary>
    Minimum,
}

/// <summary>
/// Settings of the SoX modulator that produces DSD
/// </summary>
public sealed record Modulator
{
    #region Internal methods

    /// <summary>
    /// The <c>sdm</c> or <c>sdm-vulkan</c> effect with its options
    /// </summary>
    /// <returns>The effect and its arguments</returns>
    internal List<string> Effect()
    {
        if (this.Kind == ModulatorKind.SdmVulkan)
            return ["sdm-vulkan"];
        List<string> effect = ["sdm"];
        if (this.Filter != SdmFilter.Default)
        {
            effect.Add("-f");
            effect.Add(SnakeCaseEnumConverter<SdmFilter>.Name(this.Filter));
        }
        if (this.Trellis is Trellis trellis)
        {
            effect.AddRange([
                "-t", trellis.Order.ToString(CultureInfo.InvariantCulture),
                "-n", trellis.Paths.ToString(CultureInfo.InvariantCulture),
                "-l", trellis.Latency.ToString(CultureInfo.InvariantCulture),
            ]);
        }
        return effect;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The modulator effect
    /// </summary>
    public required ModulatorKind Kind { get; init; }

    /// <summary>
    /// The <c>sdm</c> filter; <see cref="SdmFilter.Default"/> with <see cref="ModulatorKind.SdmVulkan"/>
    /// </summary>
    public required SdmFilter Filter { get; init; }

    /// <summary>
    /// Trellis search of <c>sdm</c>; off when absent, and must be absent with <see cref="ModulatorKind.SdmVulkan"/>
    /// </summary>
    public Trellis? Trellis { get; init; }

    /// <summary>
    /// <c>sdm</c> with the filter the SoX fork picks for the rate and no trellis search
    /// </summary>
    public static Modulator Default { get; } = new Modulator { Kind = ModulatorKind.Sdm, Filter = SdmFilter.Default };

    #endregion
}

/// <summary>
/// The modulator effect of the SoX fork
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<ModulatorKind>))]
public enum ModulatorKind
{
    /// <summary>
    /// <c>sdm</c>, on the CPU, with its filters and trellis search
    /// </summary>
    Sdm,

    /// <summary>
    /// <c>sdm-vulkan</c>, on the Vulkan device: a fixed second-order MASH that takes no options and lowers the level
    /// by 3 dB
    /// </summary>
    SdmVulkan,
}

/// <summary>
/// The filter of <c>sdm</c>, named as its <c>-f</c> option names it
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<SdmFilter>))]
public enum SdmFilter
{
    /// <summary>
    /// The modulator the SoX fork picks for the rate
    /// </summary>
    [JsonStringEnumMemberName("default")]
    Default,

    /// <summary>
    /// Fourth-order modulator
    /// </summary>
    [JsonStringEnumMemberName("sdm-4")]
    Sdm4,

    /// <summary>
    /// Fifth-order modulator
    /// </summary>
    [JsonStringEnumMemberName("sdm-5")]
    Sdm5,

    /// <summary>
    /// Sixth-order modulator
    /// </summary>
    [JsonStringEnumMemberName("sdm-6")]
    Sdm6,

    /// <summary>
    /// Seventh-order modulator
    /// </summary>
    [JsonStringEnumMemberName("sdm-7")]
    Sdm7,

    /// <summary>
    /// Eighth-order modulator
    /// </summary>
    [JsonStringEnumMemberName("sdm-8")]
    Sdm8,

    /// <summary>
    /// Fourth-order CLANS modulator
    /// </summary>
    [JsonStringEnumMemberName("clans-4")]
    Clans4,

    /// <summary>
    /// Fifth-order CLANS modulator
    /// </summary>
    [JsonStringEnumMemberName("clans-5")]
    Clans5,

    /// <summary>
    /// Sixth-order CLANS modulator
    /// </summary>
    [JsonStringEnumMemberName("clans-6")]
    Clans6,

    /// <summary>
    /// Seventh-order CLANS modulator
    /// </summary>
    [JsonStringEnumMemberName("clans-7")]
    Clans7,

    /// <summary>
    /// Eighth-order CLANS modulator
    /// </summary>
    [JsonStringEnumMemberName("clans-8")]
    Clans8,
}

/// <summary>
/// Parameters of the modulator's trellis search
/// </summary>
/// <param name="Order">The order of the search filter</param>
/// <param name="Paths">The paths kept</param>
/// <param name="Latency">The decision delay, in samples</param>
public sealed record Trellis(byte Order, byte Paths, ushort Latency)
{
    #region Constants

    /// <summary>
    /// The lowest <see cref="Order"/> the SoX fork accepts
    /// </summary>
    public const byte MinOrder = 3;

    /// <summary>
    /// The highest <see cref="Order"/> the SoX fork accepts
    /// </summary>
    public const byte MaxOrder = 32;

    /// <summary>
    /// The fewest <see cref="Paths"/> the SoX fork accepts
    /// </summary>
    public const byte MinPaths = 4;

    /// <summary>
    /// The most <see cref="Paths"/> the SoX fork accepts
    /// </summary>
    public const byte MaxPaths = 32;

    /// <summary>
    /// The shortest <see cref="Latency"/> the SoX fork accepts
    /// </summary>
    public const ushort MinLatency = 100;

    /// <summary>
    /// The longest <see cref="Latency"/> the SoX fork accepts
    /// </summary>
    public const ushort MaxLatency = 2048;

    #endregion

    #region Properties

    /// <summary>
    /// The values the SoX fork uses when a search is asked without them
    /// </summary>
    public static Trellis Default { get; } = new Trellis(13, 8, 1024);

    #endregion
}
