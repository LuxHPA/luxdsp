// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Media;
using System.Buffers.Binary;

namespace LuxDsp.Server.Tests;

/// <summary>
/// A 16-bit stereo FLAC file of about 2 MB with real headers and empty frames, small ones in its first half and large
/// ones in the second, so that bytes and samples are not in proportion
/// </summary>
internal sealed class SyntheticFlac
{
    #region Constants

    /// <summary>
    /// The sample rate
    /// </summary>
    public const uint Rate = 44_100;

    /// <summary>
    /// The frames of the file
    /// </summary>
    private const int FrameCount = 400;

    /// <summary>
    /// The frames from a seek point to the next
    /// </summary>
    private const int FramesPerPoint = 10;

    /// <summary>
    /// Samples per channel of a frame with fixed blocks
    /// </summary>
    private const ushort FixedBlock = 4096;

    /// <summary>
    /// The fewest samples per channel of a frame with variable blocks
    /// </summary>
    private const ushort SmallestBlock = 1152;

    /// <summary>
    /// The most samples per channel of a frame with variable blocks
    /// </summary>
    private const ushort LargestBlock = 4608;

    #endregion

    #region Constructor

    /// <summary>
    /// Writes the file
    /// </summary>
    /// <param name="variable">Whether the block size varies</param>
    /// <param name="total">Whether STREAMINFO tells the samples of the file</param>
    /// <param name="falseSyncs">Whether the frames hold bytes that look like frame headers</param>
    /// <param name="tableShift">
    /// The frames between the one a seek point names and the one its offset leads to; <see langword="null"/> for no
    /// seek table
    /// </param>
    public SyntheticFlac(bool variable, bool total = true, bool falseSyncs = false, int? tableShift = null)
    {
        List<byte> audio = new List<byte>();
        List<(long Byte, ulong Sample)> frames = new List<(long Byte, ulong Sample)>();
        for (int index = 0; index < FrameCount; index++)
        {
            int block = variable ? SmallestBlock + index * 977 % (LargestBlock - SmallestBlock + 1) : FixedBlock;
            frames.Add((audio.Count, this.Samples));
            audio.AddRange(FrameHeader(variable, variable ? this.Samples : (ulong)index, block));
            byte[] body = new byte[index < FrameCount / 2 ? 2000 : 8000];
            if (falseSyncs && index > 0)
            {
                // A valid header no frame goes on from, then two that go on from each other with a wrong CRC-8
                byte[] lone = FrameHeader(variable, 0, block);
                byte[] first = FrameHeader(variable, 0, block);
                byte[] second = FrameHeader(variable, variable ? (ulong)block : 1, block);
                first[^1] ^= 0xff;
                second[^1] ^= 0xff;
                lone.CopyTo(body, body.Length / 2);
                first.CopyTo(body, body.Length / 2 + 100);
                second.CopyTo(body, body.Length / 2 + 200);
            }

            audio.AddRange(body);
            this.Samples += (ulong)block;
        }

        byte[] info = new byte[FlacHeaders.StreamInfoBytes];
        BinaryPrimitives.WriteUInt16BigEndian(info, variable ? SmallestBlock : FixedBlock);
        BinaryPrimitives.WriteUInt16BigEndian(info.AsSpan(2), variable ? LargestBlock : FixedBlock);
        ulong packed = ((ulong)Rate << 44) | (1ul << 41) | (15ul << 36) | (total ? this.Samples : 0);
        BinaryPrimitives.WriteUInt64BigEndian(info.AsSpan(10), packed);
        info.AsSpan(18).Fill(0xaa);

        byte[] table = [];
        if (tableShift is int shift)
        {
            table = new byte[4 + FrameCount / FramesPerPoint * 18];
            table[0] = 0x83;
            BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(2), (ushort)(table.Length - 4));
            for (int index = 0; index < FrameCount; index += FramesPerPoint)
            {
                Span<byte> point = table.AsSpan(4 + index / FramesPerPoint * 18);
                long offset = frames[Math.Clamp(index + shift, 0, FrameCount - 1)].Byte;
                BinaryPrimitives.WriteUInt64BigEndian(point, frames[index].Sample);
                BinaryPrimitives.WriteInt64BigEndian(point.Slice(8), offset);
            }
        }

        byte infoType = (byte)(table.Length == 0 ? 0x80 : 0);
        byte[] head = [.. FlacHeaders.Marker, infoType, 0, 0, FlacHeaders.StreamInfoBytes, .. info, .. table];
        this.Content = [.. head, .. audio];
        this.Frames = frames.ConvertAll(frame => (frame.Byte + head.Length, frame.Sample));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A frame header with its CRC-8
    /// </summary>
    /// <param name="variable">Whether the block size varies</param>
    /// <param name="number">The number of the first sample with variable blocks, otherwise of the frame</param>
    /// <param name="block">The samples per channel</param>
    /// <returns>The header</returns>
    private static byte[] FrameHeader(bool variable, ulong number, int block)
    {
        // The number in UTF-8 coding: the bytes after the first carry 6 bits each, the first what its prefix leaves
        int extra = 0;
        while (number >> (extra == 0 ? 7 : 6 + 5 * extra) != 0)
            extra++;

        List<byte> header = [0xff, (byte)(variable ? 0xf9 : 0xf8), 0x70, 0x18];
        header.Add((byte)((extra == 0 ? 0 : 0xff00 >> (extra + 1)) | (int)(number >> (6 * extra))));
        for (int left = extra - 1; left >= 0; left--)
            header.Add((byte)(0x80 | (int)((number >> (6 * left)) & 0x3f)));

        byte[] bytes = [.. header, (byte)((block - 1) >> 8), (byte)(block - 1), 0];
        while (FlacHeaders.Frame(bytes, out _) != true)
            bytes[^1]++;

        return bytes;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The bytes of the file
    /// </summary>
    public byte[] Content { get; }

    /// <summary>
    /// The byte each frame starts at and its first sample
    /// </summary>
    public IReadOnlyList<(long Byte, ulong Sample)> Frames { get; }

    /// <summary>
    /// The samples per channel of the file
    /// </summary>
    public ulong Samples { get; }

    #endregion
}
