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

    #endregion

    #region Internal methods

    /// <summary>
    /// Units per second of <paramref name="format"/>: its sample rate, or its bit rate for DSD
    /// </summary>
    /// <param name="format">The output format</param>
    /// <returns>The sample rate of PCM, the bit rate of DSD</returns>
    internal static uint OutputRate(AudioFormat format) => format switch
    {
        AudioFormat.Pcm pcm => pcm.SampleRateHz,
        AudioFormat.Dsd dsd => dsd.BitRateHz,
        _ => throw new InvalidOperationException("unknown audio format"),
    };

    #endregion
}
