using LuxDsp.Engine.Pipeline;
using System.Buffers;
using System.Buffers.Binary;
using System.Threading.Channels;

namespace LuxDsp.Tests;

/// <summary>
/// The Ogg Opus output of a chain: the pages its reader takes apart into packets, and the blocks the packets go into
/// </summary>
public sealed class OpusOutputTests
{
    #region Constants

    /// <summary>
    /// The pre-skip the epoch of the tests declares
    /// </summary>
    private const uint CodecDelay = 312;

    /// <summary>
    /// The serial number of the stream of the tests
    /// </summary>
    private const uint Serial = 0x1234_5678;

    /// <summary>
    /// The TOC of a 20 ms CELT stereo packet of one frame: 960 units
    /// </summary>
    private const byte CeltToc = 0xFC;

    #endregion

    #region Public methods

    /// <summary>
    /// A packet that spans pages comes out whole with the page that ends it, and the granule position of the last page
    /// gives the padding of the last packets
    /// </summary>
    [Fact]
    public void APacketSpanningPagesComesOutWhole()
    {
        byte[] spanning = Packet(600);
        byte[] last = Packet(3);
        OggOpusReader reader = new OggOpusReader(CodecDelay);
        ReadOnlySequence<byte> buffer = new ReadOnlySequence<byte>([
            .. Headers(CodecDelay),
            .. Page(0x00, 0, 2, [255], spanning.AsSpan(0, 255)),
            .. Page(0x01, 0, 3, [255], spanning.AsSpan(255, 255)),
            .. Page(0x01, 0, 4, [90], spanning.AsSpan(510)),
            .. Page(0x04, 1_900, 5, [3], last),
        ]);

        Assert.True(reader.TryReadPage(ref buffer));
        Assert.True(reader.TryReadPage(ref buffer));
        for (int page = 0; page < 2; page++)
        {
            Assert.True(reader.TryReadPage(ref buffer));
            Assert.Empty(reader.Sizes);
        }
        Assert.True(reader.TryReadPage(ref buffer));
        Assert.Equal(new PacketSize(600, 960), Assert.Single(reader.Sizes));
        Assert.Equal(spanning, reader.Packets.ToArray());
        Assert.False(reader.Ended);
        Assert.True(reader.TryReadPage(ref buffer));
        Assert.Equal(new PacketSize(3, 960), Assert.Single(reader.Sizes));
        Assert.True(reader.Ended);
        Assert.Equal(20ul, reader.Padding);
        Assert.True(buffer.IsEmpty);
    }

    /// <summary>
    /// An identification header with a pre-skip other than the one of the epoch is refused
    /// </summary>
    [Fact]
    public void APreSkipOtherThanTheEpochsIsRefused()
    {
        OggOpusReader reader = new OggOpusReader(CodecDelay);
        ReadOnlySequence<byte> buffer = new ReadOnlySequence<byte>(Headers(CodecDelay + 1));

        Assert.Throws<InvalidOperationException>(() => reader.TryReadPage(ref buffer));
    }

    /// <summary>
    /// A stream that stops before its last page leaves the reader not ended, and a page cut short stays in the buffer
    /// </summary>
    [Fact]
    public void AStreamWithoutItsLastPageIsNotEnded()
    {
        byte[] audio = Page(0x00, 960, 2, [3], Packet(3));
        OggOpusReader reader = new OggOpusReader(CodecDelay);
        ReadOnlySequence<byte> buffer = new ReadOnlySequence<byte>([.. Headers(CodecDelay), .. audio, .. audio.AsSpan(0, audio.Length - 1)]);

        while (reader.TryReadPage(ref buffer))
            Assert.False(reader.Ended);

        Assert.Equal(audio.Length - 1, buffer.Length);
        Assert.False(reader.Ended);
        Assert.Equal(0ul, reader.Padding);
    }

    /// <summary>
    /// The padding of the last block is taken from its units only when it is shorter than them; a block that had no
    /// room for a packet goes to the delivery with its own units
    /// </summary>
    /// <param name="padding">The padding of the stream</param>
    /// <param name="accepted">Whether the last block takes it</param>
    [Theory]
    [InlineData(959ul, true)]
    [InlineData(960ul, false)]
    [InlineData(1_000ul, false)]
    public async Task ThePaddingMustBeShorterThanTheLastBlock(ulong padding, bool accepted)
    {
        Channel<Epoch.Output> outputs = Channel.CreateUnbounded<Epoch.Output>();
        byte[] packet = Packet(3);
        using (Epoch.Chunker chunker = new Epoch.Chunker(outputs.Writer, new Notify(), new Notify(), 8, null, 0, CancellationToken.None))
        {
            await chunker.AppendPacketAsync(packet, 960);
            await chunker.AppendPacketAsync(packet, 960);
            if (accepted)
                await chunker.FinishAsync(padding);
            else
                await Assert.ThrowsAsync<InvalidOperationException>(async () => await chunker.FinishAsync(padding));
        }

        List<uint> units = new List<uint>();
        while (outputs.Reader.TryRead(out Epoch.Output output))
        {
            units.Add(output.Units);
            ArrayPool<byte>.Shared.Return(output.Data);
        }
        uint[] expected = accepted ? [960, 960 - (uint)padding] : [960];
        Assert.Equal(expected, units);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A CELT packet of <paramref name="length"/> bytes that decodes to 960 units
    /// </summary>
    /// <param name="length">The bytes of the packet</param>
    /// <returns>The packet</returns>
    private static byte[] Packet(int length)
    {
        byte[] packet = new byte[length];
        packet[0] = CeltToc;
        for (int index = 1; index < length; index++)
            packet[index] = (byte)index;
        return packet;
    }

    /// <summary>
    /// The pages of the identification header with <paramref name="preSkip"/> and of the comment header
    /// </summary>
    /// <param name="preSkip">The pre-skip the header declares</param>
    /// <returns>The two pages</returns>
    private static byte[] Headers(uint preSkip)
    {
        byte[] head = new byte[19];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1;
        head[9] = (byte)PipelineFormat.OutputChannels;
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(10), (ushort)preSkip);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), 48_000);
        byte[] tags = new byte[16];
        "OpusTags"u8.CopyTo(tags);
        return [.. Page(0x02, 0, 0, [19], head), .. Page(0x00, 0, 1, [16], tags)];
    }

    /// <summary>
    /// An Ogg page of the stream of the tests
    /// </summary>
    /// <param name="flags">The flags of the page</param>
    /// <param name="granule">Its granule position</param>
    /// <param name="sequence">Its sequence number</param>
    /// <param name="lacing">Its segment table</param>
    /// <param name="body">The bytes of its segments</param>
    /// <returns>The page</returns>
    private static byte[] Page(byte flags, long granule, uint sequence, byte[] lacing, ReadOnlySpan<byte> body)
    {
        byte[] page = new byte[27 + lacing.Length + body.Length];
        "OggS"u8.CopyTo(page);
        page[5] = flags;
        BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(6), granule);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(14), Serial);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), sequence);
        page[26] = (byte)lacing.Length;
        lacing.CopyTo(page, 27);
        body.CopyTo(page.AsSpan(27 + lacing.Length));
        return page;
    }

    #endregion
}
