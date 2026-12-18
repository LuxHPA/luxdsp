// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The reference of an item of the library of LMS: the <c>key:id</c> term that selects it in the database queries and
/// in <c>playlistcontrol</c>, such as <c>album_id:3</c>
/// </summary>
/// <param name="Key">The key of the term, one of the constants of this type</param>
/// <param name="Id">The id of the item: digits, after a minus for a track of an online service</param>
internal sealed record LmsLibraryRef(string Key, string Id)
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
    public static LmsLibraryRef Parse(string text, params ReadOnlySpan<string> keys)
    {
        int colon = text.IndexOf(':');
        string key = colon < 0 ? "" : text.Substring(0, colon);
        string id = text.Substring(colon + 1);
        string digits = id.StartsWith('-') ? id.Substring(1) : id;
        if (colon <= 0 || !keys.Contains(key) || digits.Length == 0 || !digits.All(char.IsAsciiDigit))
            throw new ControlException(ControlErrorKind.NotFound, $"unknown item {text}");

        return new LmsLibraryRef(key, id);
    }

    /// <summary>
    /// The reference of the item <paramref name="id"/> of the library under <paramref name="key"/>, when LMS gives the id
    /// </summary>
    /// <param name="key">The key of the item, one of the constants of this type</param>
    /// <param name="id">The id of the item</param>
    /// <returns>The reference, <see langword="null"/> without an id</returns>
    public static string? TermOf(string key, string? id)
    {
        return string.IsNullOrEmpty(id) ? null : new LmsLibraryRef(key, id).Term;
    }

    /// <summary>
    /// The reference of <paramref name="track"/> in the library
    /// </summary>
    /// <param name="track">A track of a status or of the library</param>
    /// <returns>The reference, <see langword="null"/> for a remote track</returns>
    public static string? TrackTermOf(LmsTrack track)
    {
        return track.Remote == true ? null : TermOf(Track, track.Id);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The term, which is also the reference
    /// </summary>
    public string Term => $"{this.Key}:{this.Id}";

    #endregion
}
