// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;
using System.Numerics;

namespace LuxDsp.Engine.Media;

/// <summary>
/// The STREAMINFO block of a FLAC stream (RFC 9639, 8.2)
/// </summary>
/// <param name="MinBlock">The fewest samples per channel of a frame, the last one aside</param>
/// <param name="MaxBlock">The most samples per channel of a frame</param>
/// <param name="Rate">The sample rate</param>
/// <param name="Channels">The channels</param>
/// <param name="Bits">The bits per sample</param>
/// <param name="Samples">The samples per channel; 0 when unknown</param>
internal readonly record struct FlacStreamInfo(
    ushort MinBlock,
    ushort MaxBlock,
    uint Rate,
    int Channels,
    ushort Bits,
    ulong Samples);

/// <summary>
/// The header of a FLAC frame (RFC 9639, 9.1)
/// </summary>
/// <param name="Variable">The block size varies: <paramref name="Number"/> counts samples, otherwise frames</param>
/// <param name="Number">The number of the first sample of the frame, or of the frame</param>
/// <param name="Block">The samples per channel of the frame</param>
internal readonly record struct FlacFrameHeader(bool Variable, ulong Number, uint Block);

/// <summary>
/// Reads the headers of a FLAC stream
/// </summary>
internal static class FlacHeaders
{
    #region Constants

    /// <summary>
    /// Bytes of the header of a metadata block
    /// </summary>
    public const int BlockHeaderBytes = 4;

    /// <summary>
    /// Bytes of the body of the STREAMINFO block
    /// </summary>
    public const int StreamInfoBytes = 34;

    /// <summary>
    /// Most bytes of a frame header, its CRC-8 included
    /// </summary>
    public const int FrameHeaderBytes = 16;

    #endregion

    #region Properties

    /// <summary>
    /// The marker a FLAC stream starts with
    /// </summary>
    public static ReadOnlySpan<byte> Marker => "fLaC"u8;

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the body of the STREAMINFO block
    /// </summary>
    /// <param name="body">The <see cref="StreamInfoBytes"/> bytes of the body</param>
    /// <returns>What it declares</returns>
    public static FlacStreamInfo StreamInfo(ReadOnlySpan<byte> body)
    {
        // The rate is 20 bits, the channels minus one 3, the bits per sample minus one 5, the samples 36
        ulong packed = BinaryPrimitives.ReadUInt64BigEndian(body.Slice(10));
        return new FlacStreamInfo(
            BinaryPrimitives.ReadUInt16BigEndian(body),
            BinaryPrimitives.ReadUInt16BigEndian(body.Slice(2)),
            (uint)(packed >> 44),
            (int)((packed >> 41) & 0x07) + 1,
            (ushort)(((packed >> 36) & 0x1f) + 1),
            packed & 0xf_ffff_ffff);
    }

    /// <summary>
    /// Reads a frame header and checks its CRC-8
    /// </summary>
    /// <param name="bytes">The bytes from the frame sync on, <c>FF F8</c> or <c>FF F9</c></param>
    /// <param name="header">The header, when it is valid</param>
    /// <returns>Whether the header is valid; <see langword="null"/> while it is incomplete</returns>
    public static bool? Frame(ReadOnlySpan<byte> bytes, out FlacFrameHeader header)
    {
        header = default;
        if (bytes.Length < 4)
            return null;

        int block = bytes[2] >> 4;
        int rate = bytes[2] & 0x0f;
        int channels = bytes[3] >> 4;
        int depth = (bytes[3] >> 1) & 0x07;
        if (block == 0 || rate == 0x0f || channels > 10 || depth == 3 || (bytes[3] & 0x01) != 0)
            return false;

        if (bytes.Length < 5)
            return null;

        // Frame or sample number in UTF-8 coding: 6 bytes at most, 7 with variable blocks
        int ones = BitOperations.LeadingZeroCount((uint)(byte)~bytes[4]) - 24;
        int extra;
        if (ones == 0)
        {
            extra = 0;
        }
        else if (ones >= 2 && ones <= 7)
        {
            extra = ones - 1;
        }
        else
        {
            return false;
        }

        if (extra > 5 && bytes[1] == 0xf8)
            return false;

        if (bytes.Length < 5 + extra)
            return null;

        ulong number = bytes[4] & (0x7fu >> ones);
        foreach (byte value in bytes.Slice(5, extra))
        {
            if ((value & 0xc0) != 0x80)
                return false;

            number = (number << 6) | (value & 0x3fu);
        }

        int blockBytes = block switch
        {
            6 => 1,
            7 => 2,
            _ => 0,
        };
        int rateBytes = rate switch
        {
            12 => 1,
            13 => 2,
            14 => 2,
            _ => 0,
        };
        int length = 5 + extra + blockBytes + rateBytes;
        if (bytes.Length <= length)
            return null;

        // CRC-8 of the header: polynomial x^8 + x^2 + x + 1, initial value 0
        byte crc = 0;
        foreach (byte value in bytes.Slice(0, length))
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ 0x07) : (byte)(crc << 1);
        }

        if (crc != bytes[length])
            return false;

        uint samples = block switch
        {
            1 => 192,
            < 6 => 576u << (block - 2),
            6 => bytes[5 + extra] + 1u,
            7 => BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(5 + extra)) + 1u,
            _ => 256u << (block - 8),
        };
        header = new FlacFrameHeader(bytes[1] == 0xf9, number, samples);
        return true;
    }

    #endregion
}
