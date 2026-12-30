// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Media;

namespace LuxDsp.Engine.Sources;

/// <summary>
/// Brings a file SoX decodes to the start of its track
/// </summary>
internal static class TrackStart
{
    #region Public methods

    /// <summary>
    /// Opens <paramref name="file"/> at the sample its track starts at, or before it: FLAC and PCM at the byte, the
    /// other containers and what cannot be located from the beginning
    /// </summary>
    /// <param name="file">The file, at the beginning of its container</param>
    /// <param name="container">The container</param>
    /// <returns>The audio to discard after decoding; the file is ready to decode</returns>
    public static async Task<TimeSpan> SeekAsync(FileSource file, Container container)
    {
        long beginning = file.Position;
        TimeSpan? discard = container switch
        {
            Container.Flac => await FlacSearch.SeekAsync(file),
            Container.Wav or Container.Aiff => await SeekPcmAsync(file),
            _ => file.Start,
        };
        if (discard is TimeSpan located)
            return located;

        await file.MoveToAsync(beginning);
        return file.Start;
    }

    /// <summary>
    /// The sample nearest to <paramref name="time"/>
    /// </summary>
    /// <param name="time">The time from the beginning of the file</param>
    /// <param name="rate">The samples per second</param>
    /// <returns>The number of the sample</returns>
    public static ulong SampleAt(TimeSpan time, uint rate) =>
        (ulong)(((UInt128)time.Ticks * rate + TimeSpan.TicksPerSecond / 2) / TimeSpan.TicksPerSecond);

    /// <summary>
    /// The time <paramref name="samples"/> last; <see cref="SampleAt"/> gives them back
    /// </summary>
    /// <param name="samples">The samples</param>
    /// <param name="rate">The samples per second</param>
    /// <returns>The time</returns>
    public static TimeSpan Duration(ulong samples, uint rate) =>
        TimeSpan.FromTicks((long)(((UInt128)samples * TimeSpan.TicksPerSecond + rate / 2) / rate));

    #endregion

    #region Private methods

    /// <summary>
    /// Opens a WAV or AIFF file at the frame its track starts at. A start past the end opens it at the last frame, so
    /// that SoX has samples to read before it discards them.
    /// </summary>
    /// <param name="file">The file, at the beginning of its container</param>
    /// <returns>The audio to discard; <see langword="null"/> when the frames have no fixed place</returns>
    private static async Task<TimeSpan?> SeekPcmAsync(FileSource file)
    {
        PcmFileHeader? header = await PcmFileHeader.ReadAsync(file.FillAsync, file.SkipAsync);
        if (header is null || header.FrameBytes == 0 || header.Rate == 0)
            return null;

        ulong left = (ulong)Math.Max((file.Length ?? long.MaxValue) - file.Position, 0);
        ulong frames = Math.Min(header.DataBytes ?? left, left) / (ulong)header.FrameBytes;
        if (frames == 0)
            return null;

        ulong start = SampleAt(file.Start, header.Rate);
        ulong passed = Math.Min(start, frames - 1);
        ulong passedBytes = passed * (ulong)header.FrameBytes;
        await file.SkipAsync(passedBytes);
        file.Unread(header.After(passedBytes));
        return Duration(start - passed, header.Rate);
    }

    #endregion
}
