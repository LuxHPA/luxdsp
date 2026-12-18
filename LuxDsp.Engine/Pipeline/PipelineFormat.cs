// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol.Messages;

namespace LuxDsp.Engine.Pipeline;

/// <summary>
/// The shape of every stream the pipeline sends to a player, and the size of its reads
/// </summary>
public static class PipelineFormat
{
    #region Constants

    /// <summary>
    /// Channels of every stream sent to a player
    /// </summary>
    public const ushort OutputChannels = 2;

    /// <summary>
    /// Most bytes of audio taken by one read inside the pipeline
    /// </summary>
    internal const int ReadBytes = 64 * 1024;

    /// <summary>
    /// Bytes of one read from the source of a track
    /// </summary>
    internal const int SourceReadBytes = 32 * 1024;

    /// <summary>
    /// The pre-skip of every Opus stream the chains write: the lookahead of the libopus 1.6.1 encoder of sox_ng2 at
    /// 48 kHz for audio, which the stream declares in its header and the player's decoder drops
    /// </summary>
    internal const uint OpusCodecDelayUnits = 312;

    #endregion

    #region Internal methods

    /// <summary>
    /// Units per second of <paramref name="format"/>: its sample rate, or its bit rate for DSD
    /// </summary>
    /// <param name="format">The output format</param>
    /// <returns>The sample rate of PCM and Opus, the bit rate of DSD</returns>
    internal static uint OutputRate(AudioFormat format) => format switch
    {
        AudioFormat.Pcm pcm => pcm.SampleRateHz,
        AudioFormat.Dsd dsd => dsd.BitRateHz,
        AudioFormat.Opus opus => opus.SampleRateHz,
        _ => throw new InvalidOperationException("unknown audio format"),
    };

    /// <summary>
    /// The units the player's decoder drops at the start of an epoch in <paramref name="format"/>
    /// </summary>
    /// <param name="format">The output format</param>
    /// <returns>The pre-skip of Opus, <see langword="null"/> for the other formats</returns>
    internal static uint? CodecDelay(AudioFormat format) => format is AudioFormat.Opus ? OpusCodecDelayUnits : null;

    #endregion
}
