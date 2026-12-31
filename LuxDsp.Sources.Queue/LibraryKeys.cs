// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// The keys of the references of the items of a music server whose players LuxDSP keeps the queues of
/// </summary>
public static class LibraryKeys
{
    #region Constants

    /// <summary>
    /// The key of the reference of an artist
    /// </summary>
    public const string Artist = "artist";

    /// <summary>
    /// The key of the reference of an album
    /// </summary>
    public const string Album = "album";

    /// <summary>
    /// The key of the reference of a track
    /// </summary>
    public const string Track = "track";

    /// <summary>
    /// The key of the reference of a genre
    /// </summary>
    public const string Genre = "genre";

    /// <summary>
    /// The key of the reference of a playlist
    /// </summary>
    public const string Playlist = "playlist";

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the reference of an item to play, made of tracks
    /// </summary>
    /// <param name="itemRef">The text of the reference</param>
    /// <param name="others">The keys it may have besides those of this class</param>
    /// <returns>The reference; the failure is the one of <see cref="LibraryRef.Parse"/></returns>
    public static LibraryRef ParsePlayed(string itemRef, params ReadOnlySpan<string> others) =>
        LibraryRef.Parse(itemRef, [Track, Album, Artist, Genre, Playlist, .. others]);

    /// <summary>
    /// Reads the reference of an item whose tracks go in a playlist
    /// </summary>
    /// <param name="add">The addition to the playlist</param>
    /// <returns>The reference; the failure is the one of <see cref="LibraryRef.Parse"/></returns>
    public static LibraryRef ParseAdded(PlaylistEdit.AddTracks add) =>
        LibraryRef.Parse(add.Ref, Track, Album, Artist, Playlist);

    /// <summary>
    /// Reads the references of albums
    /// </summary>
    /// <param name="albumRefs">The texts of the references</param>
    /// <param name="idOf">The id of an album, checked as the music server writes its ids</param>
    /// <returns>
    /// The references; the failure is the one of <see cref="LibraryRef.Parse"/> or of <paramref name="idOf"/>
    /// </returns>
    public static IReadOnlyList<LibraryRef> ParseAlbums(
        IReadOnlyList<string> albumRefs, Func<LibraryRef, string> idOf) =>
        [.. albumRefs.Select(albumRef => new LibraryRef(Album, idOf(LibraryRef.Parse(albumRef, Album))))];

    #endregion
}
