// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The references of the items of the library of LMS: the <c>key:id</c> terms that select them in the database queries and
/// in <c>playlistcontrol</c>, such as <c>album_id:3</c>. The ids are digits, after a minus for a track of an online service.
/// </summary>
internal static class LmsLibraryRef
{
    #region Constants

    /// <summary>
    /// The key of an artist
    /// </summary>
    public const string Artist = "artist_id";

    /// <summary>
    /// The key of an album
    /// </summary>
    public const string Album = "album_id";

    /// <summary>
    /// The key of a track
    /// </summary>
    public const string Track = "track_id";

    /// <summary>
    /// The key of a genre
    /// </summary>
    public const string Genre = "genre_id";

    /// <summary>
    /// The key of a saved playlist
    /// </summary>
    public const string Playlist = "playlist_id";

    #endregion

    #region Public methods

    /// <summary>
    /// The reference <paramref name="text"/>, whose key is one of <paramref name="keys"/>
    /// </summary>
    /// <param name="text">The reference</param>
    /// <param name="keys">The keys it may have</param>
    /// <returns>The reference</returns>
    /// <exception cref="ControlException">The reference is not of one of <paramref name="keys"/></exception>
    public static LibraryRef Parse(string text, params ReadOnlySpan<string> keys)
    {
        LibraryRef item = LibraryRef.Parse(text, keys);
        string digits = item.Id.StartsWith('-') ? item.Id.Substring(1) : item.Id;
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit))
            throw new ControlException(ControlErrorKind.NotFound, $"unknown item {text}");

        return item;
    }

    /// <summary>
    /// The reference of <paramref name="track"/> in the library
    /// </summary>
    /// <param name="track">A track of a status or of the library</param>
    /// <returns>The reference, <see langword="null"/> for a remote track</returns>
    public static string? TrackTermOf(LmsTrack track)
    {
        return track.Remote == true ? null : LibraryRef.TermOf(Track, track.Id);
    }

    #endregion
}
