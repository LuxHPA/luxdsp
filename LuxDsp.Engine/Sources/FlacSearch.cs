// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Media;
using System.Buffers;
using System.Buffers.Binary;

namespace LuxDsp.Engine.Sources;

/// <summary>
/// Opens a FLAC file at a frame near the start of its track. The seek table and the proportion between bytes and
/// samples only tell where to look: the frame it opens at is always one whose header has been read there and is
/// confirmed by the header of the frame that follows.
/// </summary>
internal sealed class FlacSearch
{
    #region Constants

    /// <summary>
    /// Bytes of a seek point
    /// </summary>
    private const int SeekPointBytes = 18;

    /// <summary>
    /// The sample number of a seek point that only holds the place
    /// </summary>
    private const ulong Placeholder = ulong.MaxValue;

    #endregion

    #region Fields

    /// <summary>
    /// The file
    /// </summary>
    private readonly FileSource _file;

    /// <summary>
    /// What the stream declares
    /// </summary>
    private readonly FlacStreamInfo _info;

    /// <summary>
    /// Bytes read at most to find a frame and the one that follows it
    /// </summary>
    private readonly int _window;

    #endregion

    #region Constructor

    /// <summary>
    /// A search in <paramref name="file"/>
    /// </summary>
    /// <param name="file">The file</param>
    /// <param name="info">What the stream declares</param>
    private FlacSearch(FileSource file, FlacStreamInfo info)
    {
        this._file = file;
        this._info = info;
        // The rest of the frame it falls in and two whole ones; a side channel takes one more bit per sample
        this._window = 3 * (info.MaxBlock * info.Channels * (info.Bits / 8 + 1) + 64);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Opens <paramref name="file"/> at a frame at or before the start of its track, behind a header SoX decodes from
    /// that frame on. A start past the end opens it near the last frame.
    /// </summary>
    /// <param name="file">The file, at the stream marker</param>
    /// <returns>The audio to discard; <see langword="null"/> when no frame could be located</returns>
    public static async Task<TimeSpan?> SeekAsync(FileSource file)
    {
        byte[] marker = new byte[FlacHeaders.Marker.Length];
        if (file.Length is not long length
            || await file.FillAsync(marker) < marker.Length
            || !marker.AsSpan().SequenceEqual(FlacHeaders.Marker))
        {
            return null;
        }

        byte[] infoBody = [];
        byte[] tags = [];
        byte[] table = [];
        byte[] block = new byte[FlacHeaders.BlockHeaderBytes];
        do
        {
            if (await file.FillAsync(block) < block.Length)
                return null;

            int type = block[0] & 0x7f;
            int size = (block[1] << 16) | (block[2] << 8) | block[3];

            // STREAMINFO, SEEKTABLE and VORBIS_COMMENT, which can name the speakers of the channels
            if (type is not (0 or 3 or 4))
            {
                await file.SkipAsync((ulong)size);
                continue;
            }

            byte[] body = new byte[size];
            if (await file.FillAsync(body) < size)
                return null;

            switch (type)
            {
                case 0:
                    infoBody = body;
                    break;
                case 3:
                    table = body;
                    break;
                default:
                    tags = [0x84, block[1], block[2], block[3], .. body];
                    break;
            }
        }
        while ((block[0] & 0x80) == 0);

        if (infoBody.Length != FlacHeaders.StreamInfoBytes)
            return null;

        FlacStreamInfo info = FlacHeaders.StreamInfo(infoBody);
        if (info.Rate == 0)
            return null;

        FlacSearch search = new FlacSearch(file, info);
        long audio = file.Position;
        ulong samples = info.Samples;
        if (samples == 0)
        {
            // Without a sample count the numbers of the first and of the last frame tell it
            if (await search.ScanAsync(audio, false) is not { Sample: 0 }
                || await search.ScanAsync(Math.Max(audio, length - search._window), true) is not FrameAt end)
            {
                return null;
            }

            samples = end.Following;
        }

        ulong start = TrackStart.SampleAt(file.Start, info.Rate);
        ulong target = Math.Min(start, samples - 1);
        Mark low = new Mark(audio, 0);
        Mark high = new Mark(length, samples);
        FrameAt? found = null;
        if (table.Length != 0)
        {
            (Mark before, Mark after) = Narrow(table, low, high, target);
            found = await search.LocateAsync(before, after, target);
        }

        found ??= await search.LocateAsync(low, high, target);
        if (found is not FrameAt frame)
            return null;

        // Without the sample count and the MD5 of the whole file, SoX starts at the first frame it meets
        infoBody[13] &= 0xf0;
        infoBody.AsSpan(14).Clear();
        byte lastBlock = (byte)(tags.Length == 0 ? 0x80 : 0);
        file.Unread([.. FlacHeaders.Marker, lastBlock, 0, 0, FlacHeaders.StreamInfoBytes, .. infoBody, .. tags]);
        return TrackStart.Duration(start - frame.Sample, info.Rate);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Narrows the audio to the seek points around <paramref name="target"/>
    /// </summary>
    /// <param name="table">The body of the SEEKTABLE block, its points in ascending order</param>
    /// <param name="low">The first frame, which the points count their bytes from</param>
    /// <param name="high">The end of the audio</param>
    /// <param name="target">The sample looked for</param>
    /// <returns>The last point at or before the sample and the first past it, where the table has them</returns>
    private static (Mark Low, Mark High) Narrow(byte[] table, Mark low, Mark high, ulong target)
    {
        Mark closest = low;
        for (int at = 0; at + SeekPointBytes <= table.Length; at += SeekPointBytes)
        {
            ulong sample = BinaryPrimitives.ReadUInt64BigEndian(table.AsSpan(at));
            ulong offset = BinaryPrimitives.ReadUInt64BigEndian(table.AsSpan(at + 8));
            if (sample == Placeholder || offset >= (ulong)(high.Byte - low.Byte))
                continue;

            Mark point = new Mark(low.Byte + (long)offset, sample);
            if (sample > target)
                return (closest, point);

            closest = point;
        }

        return (closest, high);
    }

    /// <summary>
    /// Opens the file at a frame at or before <paramref name="target"/> and about <see cref="FileSource.NearBytes"/>
    /// from it at most
    /// </summary>
    /// <param name="low">A frame at or before the sample</param>
    /// <param name="high">A place past the sample</param>
    /// <param name="target">The sample looked for</param>
    /// <returns>
    /// The frame; <see langword="null"/> when it is not between the two or the server ignores offsets
    /// </returns>
    private async Task<FrameAt?> LocateAsync(Mark low, Mark high, ulong target)
    {
        bool halve = false;
        while (low.Byte < high.Byte)
        {
            long range = high.Byte - low.Byte;
            long ahead = Ahead(low, high, target);

            // A proportion that no longer narrows the range gives way to its middle
            long from = ahead <= FileSource.NearBytes
                ? low.Byte
                : low.Byte + (halve ? range / 2 : ahead) - FileSource.NearBytes / 2;
            FrameAt? found = await this.ScanAsync(from, false);
            if (!this._file.Seekable)
                return null;

            if (found is FrameAt frame && frame.Sample <= target)
            {
                low = new Mark(frame.Byte, frame.Sample);
                if (low.Byte >= high.Byte || Ahead(low, high, target) <= FileSource.NearBytes)
                    return frame;
            }
            else if (from == low.Byte)
            {
                return null;
            }
            else
            {
                high = new Mark(from, found?.Sample ?? high.Sample);
            }

            halve = high.Byte - low.Byte > range / 2;
        }

        return null;
    }

    /// <summary>
    /// The bytes from <paramref name="low"/> to <paramref name="target"/>, in proportion to the samples
    /// </summary>
    /// <param name="low">A place at or before the sample</param>
    /// <param name="high">A place past the sample</param>
    /// <param name="target">The sample</param>
    /// <returns>The estimate</returns>
    private static long Ahead(Mark low, Mark high, ulong target) =>
        (long)((UInt128)(target - low.Sample) * (ulong)(high.Byte - low.Byte) / (high.Sample - low.Sample));

    /// <summary>
    /// Moves to <paramref name="from"/> and looks for frames in the window that follows
    /// </summary>
    /// <param name="from">The byte to look from</param>
    /// <param name="last">
    /// Look for the last frame of the window, otherwise for the first, which the file is left at
    /// </param>
    /// <returns>The frame, <see langword="null"/> when there is none or the server ignores offsets</returns>
    private async Task<FrameAt?> ScanAsync(long from, bool last)
    {
        if (!await this._file.TryMoveAsync(from))
            return null;

        List<FrameAt> candidates = new List<FrameAt>();
        FrameAt? confirmed = null;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(this._window);
        try
        {
            int length = 0;
            int next = 0;
            while (length < this._window)
            {
                int count = await this._file.ReadAsync(buffer.AsMemory(length, this._window - length));
                if (count == 0)
                    break;

                length += count;
                for (; next + FlacHeaders.FrameHeaderBytes <= length; next++)
                {
                    ReadOnlySpan<byte> bytes = buffer.AsSpan(next, FlacHeaders.FrameHeaderBytes);
                    if (bytes[0] != 0xff
                        || (bytes[1] & 0xfe) != 0xf8
                        || FlacHeaders.Frame(bytes, out FlacFrameHeader header) != true
                        || (!header.Variable && this._info.MinBlock != this._info.MaxBlock))
                    {
                        continue;
                    }

                    // A CRC-8 lets false headers through: the frame that goes on from another one confirms it
                    ulong sample = header.Variable ? header.Number : header.Number * this._info.MinBlock;
                    FrameAt frame = new FrameAt(from + next, sample, sample + header.Block);
                    int previous = candidates.FindIndex(candidate => candidate.Following == sample);
                    if (previous >= 0 && last)
                    {
                        confirmed = frame;
                    }
                    else if (previous >= 0)
                    {
                        int at = (int)(candidates[previous].Byte - from);
                        this._file.Unread(buffer.AsSpan(at, length - at));
                        return candidates[previous];
                    }

                    candidates.Add(frame);
                }
            }

            return confirmed;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A sample and the byte it is at or near
    /// </summary>
    /// <param name="Byte">The byte of the file</param>
    /// <param name="Sample">The sample</param>
    private readonly record struct Mark(long Byte, ulong Sample);

    /// <summary>
    /// A frame of the file
    /// </summary>
    /// <param name="Byte">The byte of the file it starts at</param>
    /// <param name="Sample">Its first sample</param>
    /// <param name="Following">The first sample of the frame that follows</param>
    private readonly record struct FrameAt(long Byte, ulong Sample, ulong Following);

    #endregion
}
