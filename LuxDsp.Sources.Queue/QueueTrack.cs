// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// A track a queue plays
/// </summary>
/// <param name="Track">What the player shows of it</param>
/// <param name="File">Its file, opened each time the track plays</param>
/// <param name="Format">
/// <see cref="SourceFormat.Dsd"/> for DSD in its container, <see cref="SourceFormat.Encoded"/> for any other: tracks
/// follow one another without a gap when both are DSD or neither is
/// </param>
/// <param name="Favorite">
/// Whether the track is among the favorites of the music server; <see langword="null"/> when it cannot be one
/// </param>
public sealed record QueueTrack(Track Track, ITrackFile File, SourceFormat Format, bool? Favorite = null)
{
    #region Public methods

    /// <summary>
    /// The <see cref="Format"/> of a file as it is on the music server
    /// </summary>
    /// <param name="extension">The extension of the file, with or without its dot</param>
    /// <returns>The format</returns>
    public static SourceFormat FormatOf(string? extension) =>
        extension?.TrimStart('.').ToLowerInvariant() is "dsf" or "dff" ? SourceFormat.Dsd : SourceFormat.Encoded;

    #endregion
}
