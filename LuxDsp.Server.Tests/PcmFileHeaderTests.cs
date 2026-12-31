// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Media;
using LuxDsp.Engine.Sources;
using LuxDsp.Sources;
using System.Buffers.Binary;
using System.Text;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The header of a WAV or AIFF file opened after its first sample. Every file is 24-bit stereo at 96 kHz.
/// </summary>
public sealed class PcmFileHeaderTests
{
    #region Constants

    /// <summary>
    /// The bytes of samples left out
    /// </summary>
    private const ulong Passed = 600;

    #endregion

    #region Static fields

    /// <summary>
    /// The format chunk of the WAV files
    /// </summary>
    private static readonly byte[] s_waveFormat =
        [.. "fmt "u8, 16, 0, 0, 0, 1, 0, 2, 0, 0x00, 0x77, 0x01, 0, 0x00, 0xca, 0x08, 0, 6, 0, 24, 0];

    #endregion

    #region Public methods

    /// <summary>
    /// A WAV file with a chunk before its samples keeps its format and declares the samples left
    /// </summary>
    [Fact]
    public Task AWaveFileDeclaresTheSamplesLeft() =>
        AssertAfterAsync(
            [
                .. "RIFF"u8, 0, 0, 1, 0, .. "WAVE"u8, .. "LIST"u8, 3, 0, 0, 0, 1, 2, 3, 0,
                .. s_waveFormat, .. "data"u8, 0x70, 0x17, 0, 0,
            ],
            6000);

    /// <summary>
    /// A WAV file that does not tell its length still does not, also when it says so in whole frames
    /// </summary>
    /// <param name="size">The length of its samples</param>
    /// <param name="frames">The frames of its samples</param>
    [Theory]
    [InlineData(uint.MaxValue, uint.MaxValue)]
    [InlineData(0x7fff_effc, 0x1555_52aa)]
    public Task AWaveFileOfUnknownLengthStaysSo(uint size, uint frames) =>
        AssertAfterAsync(
            [
                .. "RIFF"u8, 0xff, 0xff, 0xff, 0xff, .. "WAVE"u8, .. s_waveFormat,
                .. "fact"u8, 4, 0, 0, 0, .. BitConverter.GetBytes(frames),
                .. "data"u8, .. BitConverter.GetBytes(size),
            ],
            null);

    /// <summary>
    /// An RF64 file declares the samples left beyond 32 bits
    /// </summary>
    [Fact]
    public Task AnRf64FileDeclaresTheSamplesLeftBeyond32Bits() =>
        AssertAfterAsync(
            [
                .. "RF64"u8, 0xff, 0xff, 0xff, 0xff, .. "WAVE"u8,
                .. "ds64"u8, 28, 0, 0, 0, 0x48, 0x70, 0x17, 0, 2, 0, 0, 0, 0x00, 0x70, 0x17, 0, 2, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                .. s_waveFormat, .. "data"u8, 0xff, 0xff, 0xff, 0xff,
            ],
            0x2_0017_7000);

    /// <summary>
    /// An AIFF or AIFF-C file whose samples start past an offset declares the samples left without it, and as many
    /// frames; one that does not tell its length still does not
    /// </summary>
    /// <param name="form">The form of the file</param>
    /// <param name="dataBytes">The bytes of its samples; <see langword="null"/> when it does not tell</param>
    [Theory]
    [InlineData("AIFF", 6000)]
    [InlineData("AIFC", 6000)]
    [InlineData("AIFF", null)]
    public async Task AnAiffFileDeclaresTheSamplesLeftWithoutItsOffset(string form, int? dataBytes)
    {
        byte[] compression = form == "AIFC" ? [.. "NONE"u8, 0, 0] : [];
        byte[] size = dataBytes is null ? [0xff, 0xff, 0xff, 0xff] : [0, 0, 0x17, 0x7c];
        byte[] after = await AssertAfterAsync(
            [
                .. "FORM"u8, 0, 1, 0, 0, .. Encoding.ASCII.GetBytes(form),
                .. "COMM"u8, 0, 0, 0, (byte)(18 + compression.Length), 0, 2, 0, 0, 0x03, 0xe8, 0, 24,
                0x40, 0x0f, 0xbb, 0x80, 0, 0, 0, 0, 0, 0, .. compression,
                .. "SSND"u8, .. size, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0,
            ],
            (ulong?)dataBytes);
        Assert.Equal(
            dataBytes is null ? uint.MaxValue : 900, BinaryPrimitives.ReadUInt32BigEndian(after.AsSpan(22)));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Reads <paramref name="original"/>, leaves out <see cref="Passed"/> bytes of its samples and reads back the
    /// header that results
    /// </summary>
    /// <param name="original">A file up to its first sample</param>
    /// <param name="dataBytes">The bytes of its samples; <see langword="null"/> when it does not tell</param>
    /// <returns>The header that results</returns>
    private static async Task<byte[]> AssertAfterAsync(byte[] original, ulong? dataBytes)
    {
        PcmFileHeader header = await ReadAsync(original);
        Assert.Equal(dataBytes, header.DataBytes);

        byte[] after = header.After(Passed);
        Assert.Equal(dataBytes - Passed, (await ReadAsync(after)).DataBytes);
        return after;
    }

    /// <summary>
    /// Reads a header and checks its format and that the first sample follows it
    /// </summary>
    /// <param name="bytes">The file up to its first sample</param>
    /// <returns>The header</returns>
    private static async Task<PcmFileHeader> ReadAsync(byte[] bytes)
    {
        FileOrigin origin = new FileOrigin(new MemoryTrackFile(bytes, true), TimeSpan.Zero);
        using FileSource source = await FileSource.OpenAsync(origin, CancellationToken.None);
        PcmFileHeader? header = await PcmFileHeader.ReadAsync(source.FillAsync, source.SkipAsync);

        Assert.NotNull(header);
        Assert.Equal((96_000u, 2, 24), (header.Rate, header.Channels, header.Bits));
        Assert.Equal((6, false), (header.FrameBytes, header.Float));
        Assert.Equal(bytes.Length, source.Position);
        return header;
    }

    #endregion
}
