// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol.Messages;

namespace LuxDsp.Sources;

/// <summary>
/// Layout of a raw PCM stream as the source declares it
/// </summary>
/// <param name="Bits">Bits per sample: 8, 16, 24 or 32</param>
/// <param name="Rate">Sample rate in Hz</param>
/// <param name="Channels">Channels: 1 or 2</param>
/// <param name="Endianness">Byte order of the samples</param>
public readonly record struct PcmLayout(ushort Bits, uint Rate, ushort Channels, Endianness Endianness);

/// <summary>
/// What the source declares about a track; the engine trusts the content of the stream over it
/// </summary>
public abstract record SourceFormat
{
    #region Constructor

    /// <summary>
    /// Restricts the derived formats to the nested ones
    /// </summary>
    private SourceFormat()
    {
    }

    #endregion

    #region Properties

    /// <summary>
    /// The PCM sample rates a source can announce, 44.1 kHz through 768 kHz
    /// </summary>
    public static IReadOnlyList<uint> PcmRatesHz { get; } =
        [44_100, 48_000, 88_200, 96_000, 176_400, 192_000, 352_800, 384_000, 705_600, 768_000];

    /// <summary>
    /// The DSD bit rates of one channel, DSD64 through DSD1024
    /// </summary>
    public static IReadOnlyList<uint> DsdRatesHz { get; } = [2_822_400, 5_644_800, 11_289_600, 22_579_200, 45_158_400];

    /// <summary>
    /// A compressed or container stream recognized from its first bytes
    /// </summary>
    public static SourceFormat Encoded { get; } = new EncodedFormat();

    /// <summary>
    /// A DSD stream in its container
    /// </summary>
    public static SourceFormat Dsd { get; } = new DsdFormat();

    /// <summary>
    /// The source has not declared its format yet; a later <see cref="SessionCommand.Format"/> completes it
    /// </summary>
    public static SourceFormat Pending { get; } = new PendingFormat();

    /// <summary>
    /// Whether the track can start with this format
    /// </summary>
    public bool IsPlayable => this is Pcm || this is RawDsd || this is EncodedFormat || this is DsdFormat;

    /// <summary>
    /// Short name for logs
    /// </summary>
    public string Label => this switch
    {
        Pcm => "pcm",
        EncodedFormat => "encoded",
        DsdFormat or RawDsd => "dsd",
        _ => "unknown",
    };

    #endregion

    #region Nested classes

    /// <summary>
    /// PCM with this layout when the stream carries no WAV or AIFF header
    /// </summary>
    /// <param name="Layout">The declared layout</param>
    public sealed record Pcm(PcmLayout Layout) : SourceFormat;

    /// <summary>
    /// DSD without a container: stereo, one byte per channel interleaved, most significant bit first
    /// </summary>
    /// <param name="BitRateHz">The bits per second of one channel</param>
    public sealed record RawDsd(uint BitRateHz) : SourceFormat;

    /// <summary>
    /// The track cannot be played; the reason fails that track only
    /// </summary>
    /// <param name="Reason">Why the declaration is not playable</param>
    public sealed record Unsupported(string Reason) : SourceFormat;

    /// <summary>
    /// The format behind <see cref="Encoded"/>
    /// </summary>
    private sealed record EncodedFormat : SourceFormat;

    /// <summary>
    /// The format behind <see cref="Dsd"/>
    /// </summary>
    private sealed record DsdFormat : SourceFormat;

    /// <summary>
    /// The format behind <see cref="Pending"/>
    /// </summary>
    private sealed record PendingFormat : SourceFormat;

    #endregion
}
