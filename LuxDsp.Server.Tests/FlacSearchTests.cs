// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Media;
using LuxDsp.Engine.Sources;
using LuxDsp.Sources;

namespace LuxDsp.Server.Tests;

/// <summary>
/// Where a FLAC file opens for a track that starts after its beginning, and what is left to discard
/// </summary>
public sealed class FlacSearchTests
{
    #region Constants

    /// <summary>
    /// The most bytes between the frame a file opens at and the one that holds the start of the track
    /// </summary>
    private const long Near = 2 * FileSource.NearBytes;

    #endregion

    #region Public methods

    /// <summary>
    /// With fixed and with variable blocks, the file opens at a frame near the start and at or before it, and the
    /// discard leads from there to the start
    /// </summary>
    /// <param name="variable">Whether the block size varies</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AFileOpensAtAFrameNearTheStart(bool variable) =>
        AssertStartsAsync(new SyntheticFlac(variable), Near);

    /// <summary>
    /// A seek table whose offsets lead to later or to earlier frames than it says leaves the start exact
    /// </summary>
    /// <param name="shift">The frames between the one a point names and the one its offset leads to</param>
    [Theory]
    [InlineData(100)]
    [InlineData(-100)]
    public Task ASeekTableWithFalseOffsetsLeavesTheStartExact(int shift) =>
        AssertStartsAsync(new SyntheticFlac(false, tableShift: shift), long.MaxValue);

    /// <summary>
    /// Bytes that look like a frame header, with a valid CRC-8 or in a sequence, are not taken for a frame
    /// </summary>
    /// <param name="variable">Whether the block size varies</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AFalseSyncIsNotTakenForAFrame(bool variable) =>
        AssertStartsAsync(new SyntheticFlac(variable, falseSyncs: true), Near);

    /// <summary>
    /// The last frame tells the samples of a file whose STREAMINFO does not
    /// </summary>
    /// <param name="variable">Whether the block size varies</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AFileOfUnknownLengthOpensNearTheStart(bool variable) =>
        AssertStartsAsync(new SyntheticFlac(variable, total: false), Near);

    /// <summary>
    /// From a server that ignores offsets the file is read from its first byte, without a third opening, and
    /// everything before the start is left to discard
    /// </summary>
    [Fact]
    public async Task AServerThatIgnoresOffsetsGivesTheWholeFile()
    {
        SyntheticFlac flac = new SyntheticFlac(false);
        MemoryTrackFile file = new MemoryTrackFile(flac.Content, false);
        TimeSpan start = TrackStart.Duration(flac.Samples / 2, SyntheticFlac.Rate);
        using FileSource source = await FileSource.OpenAsync(new FileOrigin(file, start), CancellationToken.None);

        Assert.Equal(start, await TrackStart.SeekAsync(source, Container.Flac));
        Assert.True((await ReadToEndAsync(source)).AsSpan().SequenceEqual(flac.Content));
        Assert.Equal(2, file.Offsets.Count);
    }

    /// <summary>
    /// A track that starts at the beginning reads the stream it was opened with, past a tag longer than the distance
    /// worth a new request too
    /// </summary>
    [Fact]
    public async Task AStartAtTheBeginningOpensTheFileOnce()
    {
        SyntheticFlac flac = new SyntheticFlac(false);
        byte[] tag = new byte[10 + (32 << 14)];
        "ID3"u8.CopyTo(tag);
        tag[7] = 32;
        MemoryTrackFile file = new MemoryTrackFile([.. tag, .. flac.Content], true);
        FileOrigin origin = new FileOrigin(file, TimeSpan.Zero);
        using FileSource source = await FileSource.OpenAsync(origin, CancellationToken.None);

        Assert.True(tag.Length > FileSource.NearBytes);
        Assert.Equal(Container.Flac, await ContainerDetection.DetectAsync(source, false));
        Assert.True((await ReadToEndAsync(source)).AsSpan().SequenceEqual(flac.Content));
        Assert.Equal([0L], file.Offsets);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Opens <paramref name="flac"/> for starts from its first samples to past its end and checks the frame each one
    /// opens at, the bytes that follow and the discard
    /// </summary>
    /// <param name="flac">The file</param>
    /// <param name="farthest">The most bytes between the frame and the one that holds the start</param>
    private static async Task AssertStartsAsync(SyntheticFlac flac, long farthest)
    {
        ulong boundary = flac.Frames[flac.Frames.Count / 2].Sample;
        ulong[] starts =
        [
            1, flac.Samples / 5, boundary - 1, boundary, boundary + 1, flac.Samples * 7 / 10,
            flac.Samples - 1, flac.Samples, flac.Samples + SyntheticFlac.Rate,
        ];
        foreach (ulong start in starts)
        {
            MemoryTrackFile file = new MemoryTrackFile(flac.Content, true);
            FileOrigin origin = new FileOrigin(file, TrackStart.Duration(start, SyntheticFlac.Rate));
            using FileSource source = await FileSource.OpenAsync(origin, CancellationToken.None);
            TimeSpan discard = await TrackStart.SeekAsync(source, Container.Flac);

            // The header SoX gets declares neither the samples nor the MD5 of the whole file
            int infoAt = FlacHeaders.Marker.Length + FlacHeaders.BlockHeaderBytes;
            byte[] head = new byte[infoAt + FlacHeaders.StreamInfoBytes];
            await source.FillAsync(head);
            Assert.Equal(0ul, FlacHeaders.StreamInfo(head.AsSpan(infoAt)).Samples);
            Assert.All(head[^16..], value => Assert.Equal(0, value));

            byte[] audio = await ReadToEndAsync(source);
            long from = flac.Content.Length - audio.Length;
            (long at, ulong sample) = Assert.Single(flac.Frames, frame => frame.Byte == from);
            Assert.True(audio.AsSpan().SequenceEqual(flac.Content.AsSpan((int)at)));
            Assert.True(sample <= start);
            Assert.Equal(start, sample + TrackStart.SampleAt(discard, SyntheticFlac.Rate));
            Assert.InRange(flac.Frames.Last(frame => frame.Sample <= start).Byte - at, 0, farthest);
        }
    }

    /// <summary>
    /// What <paramref name="source"/> has left
    /// </summary>
    /// <param name="source">The source</param>
    /// <returns>The bytes</returns>
    private static async Task<byte[]> ReadToEndAsync(FileSource source)
    {
        byte[] buffer = new byte[4 * 1024 * 1024];
        return buffer[..await source.FillAsync(buffer)];
    }

    #endregion
}
