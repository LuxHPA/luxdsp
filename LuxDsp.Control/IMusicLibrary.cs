// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Control;

/// <summary>
/// The library of a music server: its artists, albums, tracks, genres and saved playlists, the favorites, the online
/// services and the internet radio as catalogs, the search and the images. The requests that take a player read what the
/// music server gives for that player. The members are safe to call from any thread, and the requests fail with
/// <see cref="ControlException"/>.
/// </summary>
public interface IMusicLibrary
{
    /// <summary>
    /// A page of the artists of the library
    /// </summary>
    /// <param name="offset">The index of the first artist</param>
    /// <param name="count">Most artists returned</param>
    /// <param name="sort">
    /// The order, one of those of <see cref="LibrarySorts"/> for the list; <see langword="null"/> for the first one
    /// </param>
    /// <param name="filter">
    /// The text the items hold, with <see cref="LibraryFilters.Artists"/>; <see langword="null"/> for all the items
    /// </param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Artist>> GetArtistsAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the albums of the library
    /// </summary>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="sort">
    /// The order, one of those of <see cref="LibrarySorts"/> for the list; <see langword="null"/> for the first one
    /// </param>
    /// <param name="filter">
    /// The text the items hold, with <see cref="LibraryFilters.Albums"/>; <see langword="null"/> for all the items
    /// </param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Album>> GetAlbumsAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the tracks of the library
    /// </summary>
    /// <param name="offset">The index of the first track</param>
    /// <param name="count">Most tracks returned</param>
    /// <param name="sort">
    /// The order, one of those of <see cref="LibrarySorts"/> for the list; <see langword="null"/> for the first one
    /// </param>
    /// <param name="filter">
    /// The text the items hold, with <see cref="LibraryFilters.Tracks"/>; <see langword="null"/> for all the items
    /// </param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Track>> GetTracksAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the genres of the library
    /// </summary>
    /// <param name="offset">The index of the first genre</param>
    /// <param name="count">Most genres returned</param>
    /// <param name="sort">
    /// The order, one of those of <see cref="LibrarySorts"/> for the list; <see langword="null"/> for the first one
    /// </param>
    /// <param name="filter">
    /// The text the items hold, with <see cref="LibraryFilters.Genres"/>; <see langword="null"/> for all the items
    /// </param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Genre>> GetGenresAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken);

    /// <summary>
    /// Where each initial letter starts in the artists of the library, with <see cref="LibraryIndexes.Artists"/>
    /// </summary>
    /// <param name="sort">
    /// The order, as for <see cref="GetArtistsAsync"/>; an order whose first key is not a name has no letters
    /// </param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The letters, in the order of the list</returns>
    Task<IReadOnlyList<IndexLetter>> GetArtistIndexAsync(LibrarySort? sort, CancellationToken cancellationToken);

    /// <summary>
    /// Where each initial letter starts in the albums of the library, with <see cref="LibraryIndexes.Albums"/>
    /// </summary>
    /// <param name="sort">
    /// The order, as for <see cref="GetAlbumsAsync"/>; an order whose first key is not a name or a title, as the year,
    /// has no letters
    /// </param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The letters, in the order of the list</returns>
    Task<IReadOnlyList<IndexLetter>> GetAlbumIndexAsync(LibrarySort? sort, CancellationToken cancellationToken);

    /// <summary>
    /// Where each initial letter starts in the genres of the library, with <see cref="LibraryIndexes.Genres"/>
    /// </summary>
    /// <param name="sort">The order, as for <see cref="GetGenresAsync"/></param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The letters, in the order of the list</returns>
    Task<IReadOnlyList<IndexLetter>> GetGenreIndexAsync(LibrarySort? sort, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the saved playlists
    /// </summary>
    /// <param name="offset">The index of the first playlist</param>
    /// <param name="count">Most playlists returned</param>
    /// <param name="sort">
    /// The order, one of those of <see cref="LibrarySorts"/> for the list; <see langword="null"/> for the first one
    /// </param>
    /// <param name="filter">
    /// The text the items hold, with <see cref="LibraryFilters.Playlists"/>; <see langword="null"/> for all the items
    /// </param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Playlist>> GetPlaylistsAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the albums added to the library last, newest first
    /// </summary>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Album>> GetNewMusicAsync(int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the albums played last, the last played first
    /// </summary>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Album>> GetRecentlyPlayedAsync(int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the favorites, for a player
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<CatalogItem>> GetFavoritesAsync(string playerId, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the favorite albums of the library, for a player
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Album>> GetFavoriteAlbumsAsync(string playerId, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the items of a folder of a catalog, or of an item of an online service with
    /// <c>FromService</c>, for a player
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="folderRef">The <see cref="CatalogItem.Ref"/> of the folder, or the reference of the item of the service</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The folder, with what it takes when the control finds it out, and the page</returns>
    Task<CatalogFolder> GetFolderAsync(string playerId, string folderRef, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the online services and apps, for a player
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="offset">The index of the first service</param>
    /// <param name="count">Most services returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Service>> GetServicesAsync(string playerId, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// The top of an online service, for a player, with a page of its items
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="serviceRef">The <see cref="Service.Ref"/></param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The top of the service</returns>
    Task<CatalogDetail> GetServiceAsync(string playerId, string serviceRef, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// The top of the internet radio, for a player, with a page of its items
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The top of the radio</returns>
    Task<CatalogDetail> GetRadioAsync(string playerId, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// An artist with a page of its albums
    /// </summary>
    /// <param name="artistRef">The <see cref="Artist.Ref"/></param>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The artist</returns>
    Task<ArtistDetail> GetArtistAsync(string artistRef, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// An album with a page of its tracks
    /// </summary>
    /// <param name="albumRef">The <see cref="Album.Ref"/></param>
    /// <param name="offset">The index of the first track</param>
    /// <param name="count">Most tracks returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The album</returns>
    Task<AlbumDetail> GetAlbumAsync(string albumRef, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// The artist of an album with a page of its other albums, those where it is a main performer, in the order of the
    /// page of the artist
    /// </summary>
    /// <param name="albumRef">The <see cref="Album.Ref"/>, of an album with an <see cref="Album.ArtistRef"/></param>
    /// <param name="offset">The index of the first album of the page</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The artist and its other albums</returns>
    Task<ArtistDetail> GetArtistAlbumsAsync(string albumRef, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the albums similar to an album, other than those of its artist; empty where the music server tells none
    /// </summary>
    /// <param name="albumRef">The <see cref="Album.Ref"/></param>
    /// <param name="offset">The index of the first album of the page</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The albums</returns>
    Task<Page<Album>> GetSimilarAlbumsAsync(string albumRef, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// What the music server knows of an album of the library, for its sheet of information
    /// </summary>
    /// <param name="albumRef">The <see cref="Album.Ref"/>, of an album not <c>FromService</c></param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The information</returns>
    Task<AlbumInfo> GetAlbumInfoAsync(string albumRef, CancellationToken cancellationToken);

    /// <summary>
    /// The formats of albums of the library, for the albums of a page that came without one with
    /// <see cref="ControlCapabilities.AlbumFormats"/>; an album the music server does not know has none
    /// </summary>
    /// <param name="albumRefs">The <see cref="Album.Ref"/> of the albums</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The formats, in the order of <paramref name="albumRefs"/></returns>
    Task<IReadOnlyList<AlbumFormat>> GetAlbumFormatsAsync(IReadOnlyList<string> albumRefs, CancellationToken cancellationToken);

    /// <summary>
    /// A genre with a page of its albums
    /// </summary>
    /// <param name="genreRef">The <see cref="Genre.Ref"/></param>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The genre</returns>
    Task<GenreDetail> GetGenreAsync(string genreRef, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A saved playlist with a page of its tracks
    /// </summary>
    /// <param name="playlistRef">The <see cref="Playlist.Ref"/></param>
    /// <param name="offset">The index of the first track</param>
    /// <param name="count">Most tracks returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The playlist</returns>
    Task<PlaylistDetail> GetPlaylistAsync(string playlistRef, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the artists that match a search, for the player that searches: those of the library, then those of
    /// the online services
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="text">The words searched</param>
    /// <param name="offset">The index of the first artist</param>
    /// <param name="count">Most artists returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Artist>> SearchArtistsAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the albums that match a search, for the player that searches: those of the library, then those of
    /// the online services
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="text">The words searched</param>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Album>> SearchAlbumsAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the tracks that match a search, for the player that searches: those of the library, then those of
    /// the online services
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="text">The words searched</param>
    /// <param name="offset">The index of the first track</param>
    /// <param name="count">Most tracks returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Track>> SearchTracksAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the playlists that match a search, for the player that searches: those of the library, then those of
    /// the online services
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="text">The words searched</param>
    /// <param name="offset">The index of the first playlist</param>
    /// <param name="count">Most playlists returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Playlist>> SearchPlaylistsAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// A page of the genres of the library that match a search, for the player that searches
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="text">The words searched</param>
    /// <param name="offset">The index of the first genre</param>
    /// <param name="count">Most genres returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<Page<Genre>> SearchGenresAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// Refuses a name another saved playlist has, before a playlist is created, renamed or saved from a queue with it
    /// </summary>
    /// <param name="name">The name</param>
    /// <param name="renamedRef">
    /// The reference of the playlist that takes the name; <see langword="null"/> for a new one
    /// </param>
    /// <param name="cancellationToken">Cancels the requests</param>
    /// <exception cref="ControlException">The name is taken: <see cref="ControlErrorKind.PlaylistExists"/></exception>
    Task CheckPlaylistNameAsync(string name, string? renamedRef, CancellationToken cancellationToken);

    /// <summary>
    /// Creates an empty saved playlist
    /// </summary>
    /// <param name="name">The name, which no other playlist has</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The new playlist</returns>
    /// <exception cref="ControlException">The music server refuses the playlist, as when the name is taken</exception>
    Task<Playlist> CreatePlaylistAsync(string name, CancellationToken cancellationToken);

    /// <summary>
    /// Changes a saved playlist
    /// </summary>
    /// <param name="edit">The change</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes once the music server made the change</returns>
    Task EditPlaylistAsync(PlaylistEdit edit, CancellationToken cancellationToken);

    /// <summary>
    /// An image of the music server, scaled to fit a square of <paramref name="pixels"/>
    /// </summary>
    /// <param name="key">The key of the image, from the model</param>
    /// <param name="pixels">The side of the square in pixels</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The image</returns>
    Task<ControlImage> GetImageAsync(string key, int pixels, CancellationToken cancellationToken);
}
