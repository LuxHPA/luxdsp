// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Profiles;
using LuxHPA.Protocol.Messages;

namespace LuxDsp.Engine.Conversion;

/// <summary>
/// Where the chains run, as the conversion sees it
/// </summary>
internal abstract record ChainBackend
{
    #region Static fields

    /// <summary>
    /// The resampler qualities within the 24 bits of the fast device profile, from the lowest
    /// </summary>
    private static readonly Quality[] s_fastQualities =
        [Quality.Quick, Quality.Low, Quality.Medium, Quality.Generic, Quality.High, Quality.Extreme];

    /// <summary>
    /// The resampler qualities within the 46 bits of the double pipeline, from the lowest
    /// </summary>
    private static readonly Quality[] s_doubleQualities = [.. s_fastQualities, Quality.VeryHigh, Quality.Ultra, Quality.Float];

    /// <summary>
    /// The resampler qualities within the 96 bits of the reference computations, from the lowest
    /// </summary>
    private static readonly Quality[] s_referenceQualities = [.. s_doubleQualities, Quality.DoubleDouble];

    /// <summary>
    /// The qualities of <see cref="s_fastQualities"/>, <see cref="s_doubleQualities"/> and
    /// <see cref="s_referenceQualities"/> without <c>rate -q</c>, their first, which does not filter the 1-bit input of
    /// DSD sources
    /// </summary>
    private static readonly Quality[] s_fastDsdQualities = s_fastQualities.Skip(1).ToArray();

    /// <summary>
    /// The qualities of <see cref="s_doubleQualities"/> that filter the 1-bit input of DSD sources
    /// </summary>
    private static readonly Quality[] s_doubleDsdQualities = s_doubleQualities.Skip(1).ToArray();

    /// <summary>
    /// The qualities of <see cref="s_referenceQualities"/> that filter the 1-bit input of DSD sources
    /// </summary>
    private static readonly Quality[] s_referenceDsdQualities = s_referenceQualities.Skip(1).ToArray();

    #endregion

    #region Public methods

    /// <summary>
    /// The resampler qualities the chains run for sources of <paramref name="kind"/>, from the lowest
    /// </summary>
    /// <param name="kind">The kind of the sources</param>
    /// <returns>The qualities, from the lowest</returns>
    public IReadOnlyList<Quality> QualitiesFor(SourceKind kind) => kind == SourceKind.Dsd ? this.Qualities.Dsd : this.Qualities.Pcm;

    /// <summary>
    /// The chains of <paramref name="backend"/>, with what the probe of <paramref name="vulkan"/> found
    /// </summary>
    /// <param name="backend">Where the chains run</param>
    /// <param name="vulkan">The Vulkan probe</param>
    /// <returns>The chains</returns>
    public static ChainBackend For(Backend backend, VulkanEngine vulkan) => backend switch
    {
        VulkanBackend { Profile: VulkanProfile profile } => new Vulkan(profile, vulkan.DeviceModulator),
        CpuReferenceBackend => new Cpu(true),
        _ => new Cpu(false),
    };

    #endregion

    #region Properties

    /// <summary>
    /// The resampler qualities the chains run, from the lowest, for PCM and for DSD sources
    /// </summary>
    private QualitySets Qualities => this switch
    {
        Vulkan { Profile: VulkanProfile.Fast } => new QualitySets(s_fastQualities, s_fastDsdQualities),
        Vulkan { Profile: VulkanProfile.Reference } => new QualitySets(s_referenceQualities, s_referenceDsdQualities),
        Cpu { Reference: true } => new QualitySets(s_referenceQualities, s_referenceDsdQualities),
        _ => new QualitySets(s_doubleQualities, s_doubleDsdQualities),
    };

    /// <summary>
    /// The resampler of the automatic choices and of the dialog defaults, linear phase: very high, or extreme where the
    /// chains do not run very high
    /// </summary>
    public Resampler DefaultResampler => new Resampler(this.Qualities.Pcm.Contains(Quality.VeryHigh) ? Quality.VeryHigh : Quality.Extreme, Phase.Linear);

    #endregion

    #region Nested classes

    /// <summary>
    /// The chains run on the CPU
    /// </summary>
    /// <param name="Reference">The chains compute in double-double</param>
    public sealed record Cpu(bool Reference) : ChainBackend;

    /// <summary>
    /// The chains run on the Vulkan device
    /// </summary>
    /// <param name="Profile">The device profile</param>
    /// <param name="DeviceModulator">The executable exposes the device modulator</param>
    public sealed record Vulkan(VulkanProfile Profile, bool DeviceModulator) : ChainBackend;

    /// <summary>
    /// The resampler qualities of a backend
    /// </summary>
    /// <param name="Pcm">The qualities for PCM sources, from the lowest</param>
    /// <param name="Dsd">The qualities for DSD sources, from the lowest</param>
    private sealed record QualitySets(Quality[] Pcm, Quality[] Dsd);

    #endregion
}

/// <summary>
/// The conversion a player applies to what it receives: the output the saved settings produce for one source, the
/// checks against the formats the player declares and the choices the output dialog offers
/// </summary>
internal static partial class Conversions
{
    #region Constants

    /// <summary>
    /// Lowest PCM source rate the server plays
    /// </summary>
    public const uint MinSourceRateHz = 44_100;

    /// <summary>
    /// PCM rate of the profile chain when the output is DSD, and of a DSD source modulated to another DSD rate
    /// </summary>
    public const uint DsdWorkingRateHz = 352_800;

    /// <summary>
    /// PCM outputs of this depth and wider are not dithered
    /// </summary>
    public const ushort UnditheredBits = 24;

    /// <summary>
    /// The rate Opus encodes and decodes at, and so the working rate of an Opus output
    /// </summary>
    public const uint OpusRateHz = 48_000;

    #endregion

    #region Static fields

    /// <summary>
    /// DSD64 through DSD1024: the rates the modulator produces
    /// </summary>
    public static readonly uint[] DsdRatesHz = [2_822_400, 5_644_800, 11_289_600, 22_579_200, 45_158_400];

    /// <summary>
    /// The bit rates of an Opus output, ascending
    /// </summary>
    public static readonly uint[] OpusBitratesKbps = [96, 128, 160, 192, 256, 320];

    /// <summary>
    /// The design rates of the noise-shaping filters of the SoX fork, which uses one within 5% of the output rate.
    /// sox_ng2 aborts with the 8 and 11.025 kHz designs of <c>shibata-A0</c> and <c>shibata-A1</c> and with the
    /// 22.05 kHz design of <c>shibata-A0</c>, which are left out.
    /// </summary>
    private static readonly ShapingDesign[] s_shapingRates =
    [
        new ShapingDesign(ShapingFilter.Lipshitz, 44_100),
        new ShapingDesign(ShapingFilter.FWeighted, 46_000),
        new ShapingDesign(ShapingFilter.ModifiedEWeighted, 46_000),
        new ShapingDesign(ShapingFilter.ImprovedEWeighted, 46_000),
        new ShapingDesign(ShapingFilter.Gesemann, 48_000),
        new ShapingDesign(ShapingFilter.Gesemann, 44_100),
        new ShapingDesign(ShapingFilter.Shibata, 48_000),
        new ShapingDesign(ShapingFilter.Shibata, 44_100),
        new ShapingDesign(ShapingFilter.Shibata, 37_800),
        new ShapingDesign(ShapingFilter.Shibata, 32_000),
        new ShapingDesign(ShapingFilter.Shibata, 22_050),
        new ShapingDesign(ShapingFilter.Shibata, 16_000),
        new ShapingDesign(ShapingFilter.Shibata, 11_025),
        new ShapingDesign(ShapingFilter.Shibata, 8_000),
        new ShapingDesign(ShapingFilter.LowShibata, 48_000),
        new ShapingDesign(ShapingFilter.LowShibata, 44_100),
        new ShapingDesign(ShapingFilter.HighShibata, 44_100),
        new ShapingDesign(ShapingFilter.ShibataA0, 44_100),
        new ShapingDesign(ShapingFilter.ShibataA0, 48_000),
        new ShapingDesign(ShapingFilter.ShibataA0, 88_200),
        new ShapingDesign(ShapingFilter.ShibataA0, 96_000),
        new ShapingDesign(ShapingFilter.ShibataA0, 192_000),
        new ShapingDesign(ShapingFilter.ShibataA1, 44_100),
        new ShapingDesign(ShapingFilter.ShibataA1, 48_000),
        new ShapingDesign(ShapingFilter.ShibataA1, 88_200),
        new ShapingDesign(ShapingFilter.ShibataA1, 96_000),
        new ShapingDesign(ShapingFilter.ShibataA1, 192_000),
        new ShapingDesign(ShapingFilter.ShibataA1, 22_050),
        new ShapingDesign(ShapingFilter.ShibataA2, 44_100),
        new ShapingDesign(ShapingFilter.ShibataA2, 48_000),
        new ShapingDesign(ShapingFilter.ShibataA2, 88_200),
        new ShapingDesign(ShapingFilter.ShibataA2, 96_000),
        new ShapingDesign(ShapingFilter.ShibataA2, 192_000),
        new ShapingDesign(ShapingFilter.ShibataA3, 44_100),
        new ShapingDesign(ShapingFilter.ShibataA3, 48_000),
        new ShapingDesign(ShapingFilter.ShibataA4, 44_100),
        new ShapingDesign(ShapingFilter.ShibataA4, 48_000),
        new ShapingDesign(ShapingFilter.ShibataA5, 44_100),
        new ShapingDesign(ShapingFilter.ShibataA5, 48_000),
        new ShapingDesign(ShapingFilter.ShibataA6, 44_100),
        new ShapingDesign(ShapingFilter.ShibataA6, 48_000),
        new ShapingDesign(ShapingFilter.ShibataB0, 44_100),
        new ShapingDesign(ShapingFilter.ShibataB0, 48_000),
        new ShapingDesign(ShapingFilter.ShibataB1, 44_100),
        new ShapingDesign(ShapingFilter.ShibataB1, 48_000),
        new ShapingDesign(ShapingFilter.ShibataB2, 44_100),
        new ShapingDesign(ShapingFilter.ShibataB2, 48_000),
        new ShapingDesign(ShapingFilter.ShibataB3, 44_100),
        new ShapingDesign(ShapingFilter.ShibataB3, 48_000),
        new ShapingDesign(ShapingFilter.ShibataB4, 44_100),
        new ShapingDesign(ShapingFilter.ShibataB4, 48_000),
        new ShapingDesign(ShapingFilter.ShibataB5, 44_100),
        new ShapingDesign(ShapingFilter.ShibataB5, 48_000),
        new ShapingDesign(ShapingFilter.ShibataB6, 44_100),
        new ShapingDesign(ShapingFilter.ShibataB6, 48_000),
    ];

    #endregion

    #region Public methods

    /// <summary>
    /// Whether <paramref name="filter"/> has a design within 5% of <paramref name="rateHz"/>
    /// </summary>
    /// <param name="filter">The noise-shaping filter</param>
    /// <param name="rateHz">The rate</param>
    /// <returns>Whether the filter has a design for the rate</returns>
    public static bool AvailableAt(this ShapingFilter filter, uint rateHz)
    {
        foreach (ShapingDesign design in s_shapingRates)
        {
            if (design.Filter == filter && Math.Abs((double)rateHz - design.RateHz) / design.RateHz <= 0.05)
                return true;
        }
        return false;
    }

    /// <summary>
    /// The rates of the families at which <paramref name="filter"/> is available, from the lowest
    /// </summary>
    /// <param name="filter">The noise-shaping filter</param>
    /// <returns>The rates, from the lowest</returns>
    public static List<uint> RatesOf(this ShapingFilter filter)
    {
        List<uint> rates = new List<uint>();
        foreach (RateFamily family in s_families)
        {
            foreach (uint root in family.Bases)
            {
                for (uint rate = root; ProfileDocument.ValidPcmRate(rate); rate *= 2)
                {
                    if (filter.AvailableAt(rate))
                        rates.Add(rate);
                }
            }
        }
        rates.Sort();
        return rates;
    }

    /// <summary>
    /// Why a player that declares <paramref name="capabilities"/> with <paramref name="info"/> takes no DSD, when it
    /// declares none and the cause is one of the known ones
    /// </summary>
    /// <param name="info">The information the player declares</param>
    /// <param name="capabilities">The capabilities the player declares; <see langword="null"/> until it declares them</param>
    /// <returns>The cause; <see langword="null"/> when the player declares DSD or none, or the cause is not a known one</returns>
    public static DsdCause? DsdCauseOf(PlayerInfo info, Capabilities? capabilities)
    {
        if (capabilities is null || capabilities.Formats.Any(format => format is AudioFormat.Dsd))
            return null;
        if (info.Device?.Capabilities is not DeviceCapabilities device)
            return null;
        if (!device.HasDsd())
            return DsdCause.DeviceWithoutDsd;
        if (info.Options is not StartOptions options || options.Dsd is not null)
            return null;
        return options.Volume == VolumeControl.Software ? DsdCause.SoftwareVolume : DsdCause.PlayerWithoutDsd;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The PCM source rates the server announces, enumerated by the checks
    /// </summary>
    private static uint[] PcmSourceRatesHz => VariantGeneration.ReferenceRates;

    #endregion

    #region Nested classes

    /// <summary>
    /// A design rate of a noise-shaping filter
    /// </summary>
    /// <param name="Filter">The filter</param>
    /// <param name="RateHz">The rate it is designed for</param>
    private sealed record ShapingDesign(ShapingFilter Filter, uint RateHz);

    #endregion
}
