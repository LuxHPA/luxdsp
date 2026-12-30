// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// The library of a music server that knows no players, as <see cref="MusicServerControl"/> shows it: the lists and the
/// playlists of <see cref="IMusicLibrary"/>, the same for every player
/// </summary>
public interface IServerLibrary
{
    /// <inheritdoc cref="IMusicLibrary.GetArtistsAsync"/>
    Task<Page<Artist>> GetArtistsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetAlbumsAsync"/>
    Task<Page<Album>> GetAlbumsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetTracksAsync"/>
    Task<Page<Track>> GetTracksAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetGenresAsync"/>
    Task<Page<Genre>> GetGenresAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetPlaylistsAsync"/>
    Task<Page<Playlist>> GetPlaylistsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetArtistIndexAsync"/>
    Task<IReadOnlyList<IndexLetter>> GetArtistIndexAsync(LibrarySort? sort, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetAlbumIndexAsync"/>
    Task<IReadOnlyList<IndexLetter>> GetAlbumIndexAsync(LibrarySort? sort, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetGenreIndexAsync"/>
    Task<IReadOnlyList<IndexLetter>> GetGenreIndexAsync(LibrarySort? sort, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetNewMusicAsync"/>
    Task<Page<Album>> GetNewMusicAsync(int offset, int count, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetRecentlyPlayedAsync"/>
    Task<Page<Album>> GetRecentlyPlayedAsync(int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the favorite albums
    /// </summary>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Album>> GetFavoriteAlbumsAsync(int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the favorite artists
    /// </summary>
    /// <param name="offset">The index of the first artist</param>
    /// <param name="count">Most artists returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Artist>> GetFavoriteArtistsAsync(int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the favorite tracks
    /// </summary>
    /// <param name="offset">The index of the first track</param>
    /// <param name="count">Most tracks returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Track>> GetFavoriteTracksAsync(int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the internet stations
    /// </summary>
    /// <param name="offset">The index of the first station</param>
    /// <param name="count">Most stations returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page; empty without <see cref="ControlCapabilities.Radio"/></returns>
    Task<CatalogDetail> GetRadioAsync(int offset, int count, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetArtistAsync"/>
    Task<ArtistDetail> GetArtistAsync(string artistRef, int offset, int count, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetAlbumAsync"/>
    Task<AlbumDetail> GetAlbumAsync(string albumRef, int offset, int count, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetArtistAlbumsAsync"/>
    Task<ArtistDetail> GetArtistAlbumsAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetSimilarAlbumsAsync"/>
    Task<Page<Album>> GetSimilarAlbumsAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetAlbumInfoAsync"/>
    Task<AlbumInfo> GetAlbumInfoAsync(string albumRef, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetAlbumFormatsAsync"/>
    Task<IReadOnlyList<AlbumFormat>> GetAlbumFormatsAsync(
        IReadOnlyList<string> albumRefs, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetGenreAsync"/>
    Task<GenreDetail> GetGenreAsync(string genreRef, int offset, int count, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.GetPlaylistAsync"/>
    Task<PlaylistDetail> GetPlaylistAsync(
        string playlistRef, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a playlist
    /// </summary>
    /// <param name="name">The name, which no other playlist has</param>
    /// <param name="tracks">Its tracks, in order</param>
    /// <param name="cancellationToken">Cancels the requests</param>
    /// <returns>The playlist</returns>
    /// <exception cref="ControlException">The name is taken: <see cref="ControlErrorKind.Failed"/></exception>
    Task<Playlist> CreatePlaylistAsync(string name, IReadOnlyList<Track> tracks, CancellationToken cancellationToken);

    /// <inheritdoc cref="IMusicLibrary.EditPlaylistAsync"/>
    Task EditPlaylistAsync(PlaylistEdit edit, CancellationToken cancellationToken);
}
