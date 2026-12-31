// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Profiles;
using LuxHPA.Protocol;
using LuxHPA.Protocol.Messages;
using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The Opus output of a chain: the packets of its Ogg stream, the audio the last page cuts and the audio an epoch drops
/// first
/// </summary>
public sealed class OpusOutputTests
{
    #region Constants

    /// <summary>
    /// The samples the encoder delays the audio by
    /// </summary>
    private const ushort CodecDelay = 312;

    /// <summary>
    /// The serial number of the stream
    /// </summary>
    private const uint Serial = 7;

    #endregion

    #region Public methods

    /// <summary>
    /// The packets come out whole, also when one takes more than a page, however the bytes arrive; what the last page
    /// leaves out is padding
    /// </summary>
    /// <param name="segment">The bytes that arrive at a time</param>
    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(65_536)]
    public async Task ThePacketsOfTheStreamAreRead(int segment)
    {
        // Two packets of 20 ms, the first longer than its page, and one of 10 ms that fills its last segment
        byte[] spanning = Packet(0xF8, 600);
        byte[] small = Packet(0xF8, 3);
        byte[] full = Packet(0xF0, 255);
        byte[] stream =
        [
            .. Headers(),
            .. Page(0, 0, 2, [255, 255], spanning.AsSpan(0, 510)),
            .. Page(1, 1920, 3, [90, 3], [.. spanning.AsSpan(510), .. small]),
            .. Page(4, 2300, 4, [255, 0], full),
        ];
        PipeReader input = PipeReader.Create(new MemoryStream(stream), new StreamPipeReaderOptions(bufferSize: segment, minimumReadSize: 1));
        OggOpusReader reader = new OggOpusReader(CodecDelay);
        List<byte> packets = new List<byte>();
        List<PacketSize> sizes = new List<PacketSize>();
        while (!reader.Ended)
        {
            ReadResult result = await input.ReadAsync();
            ReadOnlySequence<byte> buffer = result.Buffer;
            while (reader.TryReadPage(ref buffer))
            {
                packets.AddRange(reader.Packets.Span);
                sizes.AddRange(reader.Sizes);
            }

            Assert.False(result.IsCompleted && !reader.Ended);
            input.AdvanceTo(buffer.Start, buffer.End);
        }

        Assert.Equal([new PacketSize(600, 960), new PacketSize(3, 960), new PacketSize(255, 480)], sizes);
        Assert.Equal([.. spanning, .. small, .. full], packets);
        Assert.Equal(100ul, reader.Padding);
    }

    /// <summary>
    /// A stream that is not the one the epoch declares is refused: another delay, a page that is missing, a packet cut
    /// by the end and a last page that counts more audio than the packets hold
    /// </summary>
    [Fact]
    public void AnotherStreamIsRefused()
    {
        byte[] packet = Packet(0xF8, 3);
        AssertRefused(CodecDelay + 1, Headers());
        AssertRefused(CodecDelay, [.. Headers(), .. Page(0, 960, 3, [3], packet)]);
        AssertRefused(CodecDelay, [.. Headers(), .. Page(4, 960, 2, [255], Packet(0xF8, 255))]);
        AssertRefused(CodecDelay, [.. Headers(), .. Page(4, 961, 2, [3], packet)]);
    }

    /// <summary>
    /// An epoch drops its first audio ahead of the encoder, as the last effect of the chain
    /// </summary>
    [Fact]
    public void TheDiscardIsTrimmedBeforeTheEncoder()
    {
        Capabilities capabilities = new Capabilities
        {
            Formats = ValueList.Create<AudioFormat>([new AudioFormat.Opus { SampleRateHz = 48_000, Channels = 2 }]),
            MaxAudioPayload = 16 * 1024,
        };
        Source source = new Source.Pcm(44_100, 16);
        RuntimeChain chain = RuntimeChain.Resolve(
            null, new PlayerConversion(false, new Mode.Opus(Conversions.OpusBitratesKbps[0])), source, capabilities, new ChainBackend.Cpu(false));
        StreamPlan plan = new StreamPlan(chain, new Front.Pcm(44_100), 1);
        Invocation sox = new Invocation("sox", []);
        Assert.Equal([.. plan.Command(sox, 0)!, "trim", "480s"], plan.Command(sox, 480));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Checks that a stream is refused while it is read
    /// </summary>
    /// <param name="codecDelay">The delay the epoch declares</param>
    /// <param name="stream">The bytes of the stream</param>
    private static void AssertRefused(uint codecDelay, byte[] stream)
    {
        OggOpusReader reader = new OggOpusReader(codecDelay);
        Assert.Throws<InvalidOperationException>(() =>
        {
            ReadOnlySequence<byte> buffer = new ReadOnlySequence<byte>(stream);
            while (reader.TryReadPage(ref buffer))
            {
            }
        });
    }

    /// <summary>
    /// A packet with recognizable bytes
    /// </summary>
    /// <param name="toc">The first byte, which tells the duration</param>
    /// <param name="length">The length</param>
    /// <returns>The packet</returns>
    private static byte[] Packet(byte toc, int length) => [toc, .. Enumerable.Range(1, length - 1).Select(index => (byte)index)];

    /// <summary>
    /// The pages of the two headers
    /// </summary>
    /// <returns>The pages</returns>
    private static byte[] Headers()
    {
        byte[] head = [.. "OpusHead"u8, 1, 2, 0, 0, 0x80, 0xBB, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(10), CodecDelay);
        byte[] tags = [.. "OpusTags"u8, 0, 0, 0, 0, 0, 0, 0, 0];
        return [.. Page(2, 0, 0, [(byte)head.Length], head), .. Page(0, 0, 1, [(byte)tags.Length], tags)];
    }

    /// <summary>
    /// An Ogg page
    /// </summary>
    /// <param name="flags">1 for a continued packet, 2 for the first page, 4 for the last one</param>
    /// <param name="granule">The samples up to its end</param>
    /// <param name="sequence">Its number</param>
    /// <param name="lacing">The length of each segment</param>
    /// <param name="body">The segments</param>
    /// <returns>The page</returns>
    private static byte[] Page(byte flags, long granule, uint sequence, byte[] lacing, ReadOnlySpan<byte> body)
    {
        byte[] header = [.. "OggS"u8, 0, flags, .. new byte[20], (byte)lacing.Length];
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(6), granule);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(14), Serial);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(18), sequence);
        return [.. header, .. lacing, .. body];
    }

    #endregion
}
