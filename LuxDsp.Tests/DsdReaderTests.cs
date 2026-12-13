using LuxDsp.Engine.Media;
using LuxHPA.Protocol.Messages;
using System.Buffers.Binary;
using System.Text;

namespace LuxDsp.Tests;

/// <summary>
/// The parsing of DSF and DFF headers and the payload the DSD reader yields from them
/// </summary>
public sealed class DsdReaderTests
{
    #region Constants

    /// <summary>
    /// The DSD64 bit rate
    /// </summary>
    private const uint BitRate = 2_822_400;

    #endregion

    #region Public methods

    /// <summary>
    /// A DSF stream yields its planar blocks as interleaved channel frames, at the declared rate
    /// </summary>
    [Fact]
    public async Task DsfBlocksBecomeInterleavedFrames()
    {
        byte[] left = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08];
        byte[] right = [0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18];
        OpenedDsd opened = await DsdReader.OpenPipeAsync(new MemoryStream(Dsf(left, right, 4, 8, 64)), CancellationToken.None);
        using DsdReader reader = opened.Reader;
        AudioFormat.Dsd format = Assert.IsType<AudioFormat.Dsd>(opened.Format);
        Assert.Equal(BitRate, format.BitRateHz);
        Assert.Equal(DsdBitOrder.MsbFirst, format.BitOrder);
        Assert.Equal(Interleave(left, right), await ReadAllAsync(reader, 64, 8));
    }

    /// <summary>
    /// A DSF stream that stores the least significant bit first yields every byte with its bits reversed
    /// </summary>
    [Fact]
    public async Task DsfLsbFirstIsReversed()
    {
        byte[] left = [0x01, 0x80, 0x0F, 0xA5];
        byte[] right = [0x02, 0x40, 0xF0, 0x3C];
        OpenedDsd opened = await DsdReader.OpenPipeAsync(new MemoryStream(Dsf(left, right, 4, 1, 32)), CancellationToken.None);
        using DsdReader reader = opened.Reader;
        byte[] expected = Interleave(left, right);
        for (int index = 0; index < expected.Length; index++)
            expected[index] = DsdReader.Reversed[expected[index]];
        Assert.Equal(expected, await ReadAllAsync(reader, 32, 8));
    }

    /// <summary>
    /// The sample count of a DSF stream drops the padding of its last block
    /// </summary>
    [Fact]
    public async Task DsfSampleCountCutsTheLastBlock()
    {
        byte[] left = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08];
        byte[] right = [0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18];
        OpenedDsd opened = await DsdReader.OpenPipeAsync(new MemoryStream(Dsf(left, right, 4, 8, 40)), CancellationToken.None);
        using DsdReader reader = opened.Reader;
        Assert.Equal(Interleave(left.AsSpan(0, 5).ToArray(), right.AsSpan(0, 5).ToArray()), await ReadAllAsync(reader, 40, 8));
    }

    /// <summary>
    /// A DFF stream yields its payload as it is, at the rate of its sound properties
    /// </summary>
    [Fact]
    public async Task DffPayloadPassesThrough()
    {
        byte[] payload = [0x01, 0x11, 0x02, 0x12, 0x03, 0x13, 0x04, 0x14, 0x05, 0x15];
        OpenedDsd opened = await DsdReader.OpenPipeAsync(new MemoryStream(Dff(payload)), CancellationToken.None);
        using DsdReader reader = opened.Reader;
        AudioFormat.Dsd format = Assert.IsType<AudioFormat.Dsd>(opened.Format);
        Assert.Equal(BitRate, format.BitRateHz);
        Assert.Equal(payload, await ReadAllAsync(reader, 40, 4));
    }

    /// <summary>
    /// A DFF stream compressed as DST is refused
    /// </summary>
    [Fact]
    public async Task DffDstIsRefused()
    {
        byte[] stream = Dff([0x01, 0x11], "DST ");
        await Assert.ThrowsAsync<InvalidDataException>(() => DsdReader.OpenPipeAsync(new MemoryStream(stream), CancellationToken.None));
    }

    /// <summary>
    /// A stream that is neither DSF nor DFF is refused
    /// </summary>
    [Fact]
    public async Task OtherContainersAreRefused()
    {
        byte[] stream = "RIFF\0\0\0\0WAVE"u8.ToArray();
        await Assert.ThrowsAsync<InvalidDataException>(() => DsdReader.OpenPipeAsync(new MemoryStream(stream), CancellationToken.None));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A stereo DSF stream of <paramref name="left"/> and <paramref name="right"/> in planar blocks of
    /// <paramref name="block"/> bytes, the last one padded with zeros
    /// </summary>
    /// <param name="left">The bytes of the left channel</param>
    /// <param name="right">The bytes of the right channel</param>
    /// <param name="block">Bytes per channel in each block</param>
    /// <param name="bitsPerSample">1 for least significant bit first, 8 for most significant bit first</param>
    /// <param name="samples">The sample count per channel the header declares</param>
    /// <returns>The whole stream</returns>
    private static byte[] Dsf(byte[] left, byte[] right, int block, uint bitsPerSample, ulong samples)
    {
        int groups = (left.Length + block - 1) / block;
        byte[] data = new byte[groups * block * 2];
        for (int group = 0; group < groups; group++)
        {
            int count = Math.Min(block, left.Length - group * block);
            left.AsSpan(group * block, count).CopyTo(data.AsSpan(group * block * 2));
            right.AsSpan(group * block, count).CopyTo(data.AsSpan(group * block * 2 + block));
        }
        byte[] stream = new byte[28 + 52 + 12 + data.Length];
        Span<byte> span = stream;
        "DSD "u8.CopyTo(span);
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(4), 28);
        BinaryPrimitives.WriteUInt64LittleEndian(span.Slice(12), (ulong)stream.Length);
        Span<byte> fmt = span.Slice(28);
        "fmt "u8.CopyTo(fmt);
        BinaryPrimitives.WriteUInt64LittleEndian(fmt.Slice(4), 52);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.Slice(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.Slice(16), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.Slice(20), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.Slice(24), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.Slice(28), BitRate);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.Slice(32), bitsPerSample);
        BinaryPrimitives.WriteUInt64LittleEndian(fmt.Slice(36), samples);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.Slice(44), (uint)block);
        Span<byte> chunk = span.Slice(80);
        "data"u8.CopyTo(chunk);
        BinaryPrimitives.WriteUInt64LittleEndian(chunk.Slice(4), (ulong)(12 + data.Length));
        data.CopyTo(chunk.Slice(12));
        return stream;
    }

    /// <summary>
    /// A stereo DFF stream of <paramref name="payload"/>, with a version chunk ahead and padded nested properties
    /// </summary>
    /// <param name="payload">The interleaved payload</param>
    /// <param name="compression">The compression type the properties declare</param>
    /// <returns>The whole stream</returns>
    private static byte[] Dff(byte[] payload, string compression = "DSD ")
    {
        List<byte> sound = new List<byte>();
        sound.AddRange("SND "u8.ToArray());
        sound.AddRange(DffChunk("FS  ", BigEndian(BitRate)));
        sound.AddRange(DffChunk("CHNL", [0x00, 0x02, (byte)'S', (byte)'L', (byte)'F', (byte)'T', (byte)'S', (byte)'R', (byte)'G', (byte)'T']));
        sound.AddRange(DffChunk("CMPR", [.. Encoding.ASCII.GetBytes(compression), 0x03, (byte)'r', (byte)'a', (byte)'w']));
        List<byte> body = new List<byte>();
        body.AddRange("DSD "u8.ToArray());
        body.AddRange(DffChunk("FVER", [0x01, 0x05, 0x00, 0x00]));
        body.AddRange(DffChunk("PROP", [.. sound]));
        body.AddRange(DffChunk("DSD ", payload));
        return DffChunk("FRM8", [.. body]);
    }

    /// <summary>
    /// A DFF chunk of <paramref name="id"/> holding <paramref name="body"/>, padded to an even length
    /// </summary>
    /// <param name="id">The chunk identifier</param>
    /// <param name="body">The chunk data</param>
    /// <returns>The chunk header, data and padding</returns>
    private static byte[] DffChunk(string id, byte[] body)
    {
        byte[] chunk = new byte[12 + body.Length + (body.Length & 1)];
        Encoding.ASCII.GetBytes(id).CopyTo(chunk, 0);
        BinaryPrimitives.WriteUInt64BigEndian(chunk.AsSpan(4), (ulong)body.Length);
        body.CopyTo(chunk, 12);
        return chunk;
    }

    /// <summary>
    /// <paramref name="value"/> as four big endian bytes
    /// </summary>
    /// <param name="value">The value</param>
    /// <returns>The bytes</returns>
    private static byte[] BigEndian(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    /// <summary>
    /// <paramref name="left"/> and <paramref name="right"/> as interleaved stereo bytes
    /// </summary>
    /// <param name="left">The bytes of the left channel</param>
    /// <param name="right">The bytes of the right channel</param>
    /// <returns>The interleaved bytes</returns>
    private static byte[] Interleave(byte[] left, byte[] right)
    {
        byte[] interleaved = new byte[left.Length * 2];
        for (int index = 0; index < left.Length; index++)
        {
            interleaved[index * 2] = left[index];
            interleaved[index * 2 + 1] = right[index];
        }
        return interleaved;
    }

    /// <summary>
    /// Reads <paramref name="reader"/> to its end in reads of at most <paramref name="readBytes"/>, checking that the
    /// bits reported add up to <paramref name="bits"/>
    /// </summary>
    /// <param name="reader">The reader</param>
    /// <param name="bits">The bits per channel expected in all</param>
    /// <param name="readBytes">The most bytes of one read</param>
    /// <returns>The payload read</returns>
    private static async Task<byte[]> ReadAllAsync(DsdReader reader, uint bits, int readBytes)
    {
        List<byte> payload = new List<byte>();
        byte[] buffer = new byte[readBytes];
        uint total = 0;
        while (true)
        {
            DsdRead read = await reader.ReadAsync(buffer);
            if (read.Bytes == 0)
                break;
            payload.AddRange(buffer.AsSpan(0, read.Bytes).ToArray());
            total += read.Bits;
        }
        Assert.Equal(bits, total);
        return [.. payload];
    }

    #endregion
}
