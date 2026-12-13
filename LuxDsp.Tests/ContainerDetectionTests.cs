using LuxDsp.Engine.Sources;
using System.Text;

namespace LuxDsp.Tests;

/// <summary>
/// The recognition of the container from the first bytes of a source, which go back to the source
/// </summary>
public sealed class ContainerDetectionTests
{
    #region Public methods

    /// <summary>
    /// A leading ID3v2 tag is dropped, the FLAC signature names the container and the bits per sample come from its
    /// STREAMINFO
    /// </summary>
    [Fact]
    public async Task Id3TagIsDroppedBeforeFlac()
    {
        byte[] flac = Flac(24);
        byte[] tag = [.. "ID3"u8, 4, 0, 0, 0, 0, 0, 10, .. new byte[10]];
        using LoopbackSource loopback = await LoopbackSource.OpenAsync([.. Head(), .. tag, .. flac]);
        Assert.Equal(Container.Flac, await ContainerDetection.DetectAsync(loopback.Source, false));
        Assert.Equal((ushort)24, await ContainerDetection.FlacBitsAsync(loopback.Source));
        Assert.Equal(flac, await loopback.ReadAllAsync(5));
    }

    /// <summary>
    /// A stream that ends inside its ID3v2 tag names no container
    /// </summary>
    [Fact]
    public async Task StreamEndingInsideTheTagIsUnknown()
    {
        byte[] tag = [.. "ID3"u8, 4, 0, 0, 0, 0, 1, 0, .. new byte[20]];
        using LoopbackSource loopback = await LoopbackSource.OpenAsync([.. Head(), .. tag]);
        Assert.Null(await ContainerDetection.DetectAsync(loopback.Source, false));
    }

    /// <summary>
    /// An MPEG frame header without a signature names MP3, unless the source may be raw PCM
    /// </summary>
    /// <param name="rawPcmPossible">The source may be raw PCM</param>
    /// <param name="expected">The name of the container expected, <see langword="null"/> for none</param>
    [Theory]
    [InlineData(false, "Mp3")]
    [InlineData(true, null)]
    public async Task MpegFrameCountsOnlyWithoutRawPcm(bool rawPcmPossible, string? expected)
    {
        byte[] frame = [0xff, 0xfb, 0x90, 0x64, .. new byte[16]];
        using LoopbackSource loopback = await LoopbackSource.OpenAsync([.. Head(), .. frame]);
        Assert.Equal(expected, (await ContainerDetection.DetectAsync(loopback.Source, rawPcmPossible))?.ToString());
        Assert.Equal(frame, await loopback.ReadAllAsync(7));
    }

    /// <summary>
    /// The first packet of an Ogg stream names its codec
    /// </summary>
    /// <param name="packet">The start of the first packet</param>
    /// <param name="expected">The name of the container expected, <see langword="null"/> for none</param>
    [Theory]
    [InlineData("OpusHead", "Opus")]
    [InlineData("\u0001vorbis\0", "Vorbis")]
    [InlineData("Speex   ", null)]
    public async Task OggPacketNamesTheCodec(string packet, string? expected)
    {
        byte[] page = [.. "OggS"u8, .. new byte[22], 1, 19, .. Encoding.ASCII.GetBytes(packet), .. new byte[11]];
        using LoopbackSource loopback = await LoopbackSource.OpenAsync([.. Head(), .. page]);
        Assert.Equal(expected, (await ContainerDetection.DetectAsync(loopback.Source, true))?.ToString());
    }

    /// <summary>
    /// The signature at the start of a stream names its container
    /// </summary>
    /// <param name="signature">The first bytes of the stream</param>
    /// <param name="expected">The name of the container expected</param>
    [Theory]
    [InlineData("RIFF\0\0\0\0WAVE", "Wav")]
    [InlineData("FORM\0\0\0\0AIFC", "Aiff")]
    [InlineData("\0\0\0\0ftypM4A ", "Mp4")]
    [InlineData("wvpk\0\0\0\0\0\0\0\0", "WavPack")]
    [InlineData("MAC \0\0\0\0\0\0\0\0", "Ape")]
    [InlineData("MP+\0\0\0\0\0\0\0\0\0", "Musepack")]
    [InlineData("DSD \0\0\0\0\0\0\0\0", "Dsf")]
    [InlineData("FRM8\0\0\0\0\0\0\0\0", "Dff")]
    public async Task SignatureNamesTheContainer(string signature, string expected)
    {
        using LoopbackSource loopback = await LoopbackSource.OpenAsync([.. Head(), .. Encoding.Latin1.GetBytes(signature)]);
        Assert.Equal(expected, (await ContainerDetection.DetectAsync(loopback.Source, true))?.ToString());
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The head of a response with a body up to the end of the connection
    /// </summary>
    /// <returns>The head bytes</returns>
    private static byte[] Head() => "HTTP/1.1 200 OK\r\n\r\n"u8.ToArray();

    /// <summary>
    /// The start of a native FLAC stream at 44.1 kHz stereo of <paramref name="bits"/> bits per sample, through its
    /// STREAMINFO block
    /// </summary>
    /// <param name="bits">Bits per sample</param>
    /// <returns>The stream bytes</returns>
    private static byte[] Flac(int bits)
    {
        byte[] stream = [.. "fLaC"u8, 0x80, 0, 0, 34, .. new byte[34]];
        // Rate 0x0AC44 in 20 bits, channels minus one in 3 bits, bits per sample minus one in 5 bits
        stream[18] = 0x0a;
        stream[19] = 0xc4;
        stream[20] = (byte)(0x40 | (1 << 1) | ((bits - 1) >> 4));
        stream[21] = (byte)(((bits - 1) & 0x0f) << 4);
        return stream;
    }

    #endregion
}
