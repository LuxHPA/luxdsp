// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Media;
using LuxDsp.Engine.Sources;
using LuxDsp.Sources;
using LuxHPA.Protocol.Messages;
using System.Buffers.Binary;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The payload of a DSF and of a DFF file as interleaved bytes, most significant bit first, from the start or from a
/// position
/// </summary>
public sealed class DsdReaderTests
{
    #region Constants

    /// <summary>
    /// The bit rate of the files: a channel byte lasts 125 microseconds
    /// </summary>
    private const uint Rate = 64_000;

    /// <summary>
    /// The bytes of each channel in a DSF block
    /// </summary>
    private const int Block = 32;

    /// <summary>
    /// The bytes of each channel: two DSF blocks and part of the third
    /// </summary>
    private const int Length = Block * 2 + 5;

    #endregion

    #region Fields

    /// <summary>
    /// The interleaved payload
    /// </summary>
    private readonly byte[] _audio = Enumerable.Range(0, Length * 2).Select(index => (byte)(index * 37 + 11)).ToArray();

    #endregion

    #region Public methods

    /// <summary>
    /// The planar blocks of a DSF file come out interleaved, in the order of the bits of the output, without the filling
    /// of the last block
    /// </summary>
    /// <param name="order">The bits per sample of the header: 1 for the least significant bit first, 8 for the most</param>
    /// <param name="start">The channel bytes to start after</param>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(8, 0)]
    [InlineData(1, 7)]
    [InlineData(1, Block)]
    [InlineData(1, Block * 2 + 3)]
    [InlineData(1, Length)]
    public async Task ADsfFileIsInterleaved(uint order, int start)
    {
        Assert.Equal(this._audio.Skip(start * 2), await ReadAsync(this.Dsf(order), start));
    }

    /// <summary>
    /// The chunks before the audio of a DFF file are passed over, padded to an even length, and what follows it is not
    /// read
    /// </summary>
    /// <param name="start">The channel bytes to start after</param>
    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(Length)]
    public async Task ADffFileIsReadToTheEndOfItsAudio(int start)
    {
        byte[] file = [.. Dff(Chunk("CMPR", "DSD \0"u8), (ulong)this._audio.Length), .. this._audio, .. Chunk("DIIN", new byte[6])];
        Assert.Equal(this._audio.Skip(start * 2), await ReadAsync(file, start));
    }

    /// <summary>
    /// A DSF file that ends inside a block, a DST file and a file of another kind are refused
    /// </summary>
    [Fact]
    public async Task ABrokenFileIsRefused()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync(this.Dsf(1)[..^1], 0));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync(Dff(Chunk("CMPR", "DST "u8), 0), 0));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadAsync("RIFF0000WAVE"u8.ToArray(), 0));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Opens a file and reads it to the end, a few bytes at a time
    /// </summary>
    /// <param name="content">The bytes of the file</param>
    /// <param name="start">The channel bytes to start after</param>
    /// <returns>The payload read</returns>
    private static async Task<byte[]> ReadAsync(byte[] content, int start)
    {
        FileOrigin origin = new FileOrigin(new MemoryTrackFile(content, true), TimeSpan.Zero);
        using FileSource source = await FileSource.OpenAsync(origin, CancellationToken.None);
        OpenedDsd opened = await DsdReader.OpenAsync(source, TimeSpan.FromSeconds(start * 8.0 / Rate));
        using DsdReader reader = opened.Reader;
        Assert.Equal(Rate, Assert.IsType<AudioFormat.Dsd>(opened.Format).BitRateHz);
        List<byte> payload = new List<byte>();
        byte[] buffer = new byte[10];
        DsdRead read;
        while ((read = await reader.ReadAsync(buffer)).Bytes > 0)
        {
            Assert.Equal((uint)read.Bytes * 4, read.Bits);
            payload.AddRange(buffer[..read.Bytes]);
        }

        return payload.ToArray();
    }

    /// <summary>
    /// A DSF file of the payload, with a chunk before the audio
    /// </summary>
    /// <param name="order">The bits per sample of the header</param>
    /// <returns>The file</returns>
    private byte[] Dsf(uint order)
    {
        byte[] audio = Enumerable.Repeat((byte)0x55, Block * 2 * 3).ToArray();
        for (int index = 0; index < this._audio.Length; index++)
        {
            byte value = this._audio[index];
            int frame = index / 2;
            int bits = Convert.ToInt32(new string(Convert.ToString(value, 2).PadLeft(8, '0').Reverse().ToArray()), 2);
            audio[frame / Block * Block * 2 + index % 2 * Block + frame % Block] = order == 1 ? (byte)bits : value;
        }

        byte[] format = new byte[40];
        uint[] fields = [1, 0, 2, 2, Rate, order];
        for (int field = 0; field < fields.Length; field++)
            BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(field * 4), fields[field]);
        BinaryPrimitives.WriteUInt64LittleEndian(format.AsSpan(24), Length * 8);
        BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(32), Block);
        byte[] body = [.. DsfChunk("fmt ", format), .. DsfChunk("note", [1, 2, 3]), .. DsfChunk("data", audio)];
        byte[] root = new byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(root, (ulong)(28 + body.Length));
        return [.. DsfChunk("DSD ", root), .. body];
    }

    /// <summary>
    /// A chunk of a DSF file, whose length covers its header
    /// </summary>
    /// <param name="id">The id of the chunk</param>
    /// <param name="content">The content</param>
    /// <returns>The chunk</returns>
    private static byte[] DsfChunk(string id, byte[] content)
    {
        byte[] size = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(size, (ulong)content.Length + 12);
        return [.. id.Select(letter => (byte)letter), .. size, .. content];
    }

    /// <summary>
    /// The header of a DFF file, up to its samples
    /// </summary>
    /// <param name="compression">The compression chunk of the sound properties</param>
    /// <param name="audioBytes">The length of the samples</param>
    /// <returns>The header</returns>
    private static byte[] Dff(byte[] compression, ulong audioBytes)
    {
        byte[] rate = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(rate, Rate);
        byte[] properties = Chunk("PROP", [.. "SND "u8, .. compression, .. Chunk("FS  ", rate), .. Chunk("CHNL", [0, 2, .. "SLFTSRGT"u8])]);
        byte[] size = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(size, audioBytes);
        return [.. "FRM8"u8, .. new byte[8], .. "DSD "u8, .. Chunk("FVER", [1, 5, 0, 0]), .. Chunk("COMT", [1, 2, 3]), .. properties, .. "DSD "u8, .. size];
    }

    /// <summary>
    /// A chunk of a DFF file, padded to an even length
    /// </summary>
    /// <param name="id">The id of the chunk</param>
    /// <param name="content">The content</param>
    /// <returns>The chunk</returns>
    private static byte[] Chunk(string id, ReadOnlySpan<byte> content)
    {
        byte[] size = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(size, (ulong)content.Length);
        return [.. id.Select(letter => (byte)letter), .. size, .. content, .. new byte[content.Length & 1]];
    }

    #endregion
}
