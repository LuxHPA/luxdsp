// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.RoonBroker;
using LuxHPA.RoonBroker.Api;
using LuxDsp.Control;
using System.Globalization;
using Album = LuxDsp.Control.Album;
using Playlist = LuxDsp.Control.Playlist;
using Track = LuxDsp.Control.Track;

namespace LuxDsp.Sources.Roon;

/// <summary>
/// The favorites of the profile of the settings and the streaming services of the Core, as catalogs
/// </summary>
/// <remarks>
/// The favorites are three folders, <c>favorites:albums</c>, <c>favorites:artists</c> and <c>favorites:tracks</c>,
/// with the favorite albums by title, artists by name and tracks by title of the library. The services are Qobuz and
/// TIDAL, those the Core is logged in to, <c>service:qobuz</c> and <c>service:tidal</c>; the top of a service lists its
/// lists as folders, <c>qobuz:</c> or <c>tidal:</c> and the key of the list, and on Qobuz the folder of its genres,
/// <c>qobuz:genres</c>, each genre <c>qobuz:genre:</c> and its id, with the lists of the genre, <c>qobuz:</c>, the key
/// of the list and the id of the genre, and its subgenres. An album of a catalog stands for the album, a track plays,
/// a playlist opens as a folder of its tracks, <c>playlist:</c>, an artist of the library as a folder of its albums,
/// <c>artist:</c>, and an artist of a service as a folder of its albums on the service, <c>qobuz:artist:</c> or
/// <c>tidal:artist:</c> and its id. A service searches with the search of the Core: its albums and tracks, and the
/// artists of the streaming services.
/// </remarks>
public sealed partial class RoonPlayerControl
{
    #region Static fields

    /// <summary>
    /// The folders of the favorites
    /// </summary>
    private static readonly CatalogItem[] s_favorites =
    [
        new CatalogItem("favorites:albums", CatalogKind.Folder, "Albums", null, null, false, false),
        new CatalogItem("favorites:artists", CatalogKind.Folder, "Artists", null, null, false, false),
        new CatalogItem("favorites:tracks", CatalogKind.Folder, "Tracks", null, null, false, false),
    ];

    /// <summary>
    /// The streaming services of the Core and their lists
    /// </summary>
    private static readonly StreamingService[] s_services =
    [
        new StreamingService(
            "qobuz",
            "Qobuz",
            session => session.FindAll<Qobuz>().FirstOrDefault()?.LoginStatus,
            [
                new ServiceList("favorite-albums", "Favorite albums", false,
                    (session, _, offset, count, token) => PageOf(session.Service<Qobuz>().GetFavoriteAlbumsAsync(offset, count, token), offset, AlbumItem)),
                new ServiceList("favorite-artists", "Favorite artists", false,
                    (session, _, offset, count, token) => PageOf(
                        session.Service<Qobuz>().GetFavoriteArtistsAsync(offset, count, token), offset, artist => ServiceArtistItem("qobuz", artist))),
                new ServiceList("favorite-tracks", "Favorite tracks", false,
                    (session, _, offset, count, token) => PageOf(session.Service<Qobuz>().GetFavoriteTracksAsync(offset, count, token), offset, TrackItem)),
                new ServiceList("my-playlists", "My playlists", false,
                    (session, _, offset, count, token) => PageOf(session.Service<Qobuz>().GetMyPlaylistsAsync(offset, count, token), offset, PlaylistItem)),
                new ServiceList("new-albums", "New releases", true,
                    (session, genres, offset, count, token) => PageOf(
                        session.Service<Qobuz>().GetNewAlbumsAsync(offset, count, genres, token), offset, AlbumItem)),
                new ServiceList("still-trending", "Still trending", true,
                    (session, genres, offset, count, token) => PageOf(
                        session.Service<Qobuz>().GetStillTrendingAlbumsAsync(offset, count, genres, token), offset, AlbumItem)),
                new ServiceList("top-albums", "Top albums", true,
                    (session, genres, offset, count, token) => PageOf(
                        session.Service<Qobuz>().GetTopAlbumsAsync(offset, count, genres, token), offset, AlbumItem)),
                new ServiceList("press-awards", "Press awards", true,
                    (session, genres, offset, count, token) => PageOf(
                        session.Service<Qobuz>().GetPressAwardsAlbumsAsync(offset, count, genres, token), offset, AlbumItem)),
                new ServiceList("qobuzissimes", "Qobuzissimes", true,
                    (session, genres, offset, count, token) => PageOf(
                        session.Service<Qobuz>().GetQobuzissimesAlbumsAsync(offset, count, genres, token), offset, AlbumItem)),
                new ServiceList("ideal-discography", "Ideal discography", true,
                    (session, genres, offset, count, token) => PageOf(
                        session.Service<Qobuz>().GetIdealDiscographyAlbumsAsync(offset, count, genres, token), offset, AlbumItem)),
                new ServiceList("editor-picks", "Editor's picks", true,
                    (session, genres, offset, count, token) => PageOf(
                        session.Service<Qobuz>().GetEditorPickPlaylistsAsync(offset, count, genres, token), offset, PlaylistItem)),
                new ServiceList("new-playlists", "New playlists", true,
                    (session, genres, offset, count, token) => PageOf(
                        session.Service<Qobuz>().GetNewPlaylistsAsync(offset, count, genres, token), offset, PlaylistItem)),
            ],
            (session, performerId, token) => session.Service<Qobuz>().GetPerformerAlbumsAsync(performerId, token),
            (session, parentId, token) => session.Service<Qobuz>().GetGenresAsync(parentId, token)),
        new StreamingService(
            "tidal",
            "TIDAL",
            session => session.FindAll<Tidal>().FirstOrDefault()?.LoginStatus,
            [
                new ServiceList("favorite-albums", "Favorite albums", false,
                    (session, _, offset, count, token) => PageOf(session.Service<Tidal>().GetFavoriteAlbumsAsync(offset, count, token), offset, AlbumItem)),
                new ServiceList("favorite-artists", "Favorite artists", false,
                    (session, _, offset, count, token) => PageOf(
                        session.Service<Tidal>().GetFavoriteArtistsAsync(offset, count, token), offset, artist => ServiceArtistItem("tidal", artist))),
                new ServiceList("favorite-tracks", "Favorite tracks", false,
                    (session, _, offset, count, token) => PageOf(session.Service<Tidal>().GetFavoriteTracksAsync(offset, count, token), offset, TrackItem)),
                new ServiceList("new-albums", "New albums", false,
                    (session, _, offset, count, token) => PageOf(session.Service<Tidal>().GetNewAlbumsAsync(offset, count, token), offset, AlbumItem)),
                new ServiceList("top-albums", "Top albums", false,
                    (session, _, offset, count, token) => PageOf(session.Service<Tidal>().GetTopAlbumsAsync(offset, count, token), offset, AlbumItem)),
                new ServiceList("recommended-albums", "Recommended albums", false,
                    (session, _, offset, count, token) => PageOf(
                        session.Service<Tidal>().GetRecommendedAlbumsAsync(offset, count, token), offset, AlbumItem)),
                new ServiceList("new-playlists", "New playlists", false,
                    (session, _, offset, count, token) => PageOf(session.Service<Tidal>().GetNewPlaylistsAsync(offset, count, token), offset, PlaylistItem)),
                new ServiceList("recommended-playlists", "Recommended playlists", false,
                    (session, _, offset, count, token) => PageOf(
                        session.Service<Tidal>().GetRecommendedPlaylistsAsync(offset, count, token), offset, PlaylistItem)),
                new ServiceList("popular-playlists", "Popular playlists", false,
                    (session, _, offset, count, token) => PageOf(
                        session.Service<Tidal>().GetPopularPlaylistsAsync(offset, count, token), offset, PlaylistItem)),
            ],
            (session, performerId, token) => session.Service<Tidal>().GetPerformerAlbumsAsync(performerId, token),
            null),
    ];

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public Task<Page<CatalogItem>> GetFavoritesAsync(string playerId, int offset, int count, CancellationToken cancellationToken)
    {
        this.MacOf(playerId);
        return Task.FromResult(new Page<CatalogItem>(offset, s_favorites.Length, [.. Slice(s_favorites, offset, count)]));
    }

    /// <inheritdoc/>
    public async Task<CatalogFolder> GetFolderAsync(string playerId, string folderRef, int offset, int count, CancellationToken cancellationToken)
    {
        this.MacOf(playerId);
        string kind = folderRef.Split(':')[0];
        switch (kind)
        {
            case "favorites":
                return new CatalogFolder(false, false, await this.FavoritesFolderAsync(folderRef, ValueOf(folderRef, kind), offset, count, cancellationToken));
            case "artist":
                return new CatalogFolder(true, true, ItemsOf((await this.GetArtistAsync(folderRef, offset, count, cancellationToken)).Albums, AlbumItem));
            case "playlist":
                return new CatalogFolder(true, true, ItemsOf((await this.GetPlaylistAsync(folderRef, offset, count, cancellationToken)).Tracks, TrackItem));
            default:
                StreamingService service = s_services.FirstOrDefault(service => service.Key == kind)
                                           ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown folder {folderRef}");
                return new CatalogFolder(false, false, await this.ServiceFolderAsync(service, folderRef, ValueOf(folderRef, kind), offset, count, cancellationToken));
        }
    }

    /// <inheritdoc/>
    public Task<Page<Service>> GetServicesAsync(string playerId, int offset, int count, CancellationToken cancellationToken)
    {
        this.MacOf(playerId);
        return this.CallAsync((session, _) =>
        {
            List<Service> services =
            [
                .. s_services
                    .Where(service => service.LoginStatus(session) == LoginStatus.LoginSucceeded)
                    .Select(service => new Service("service:" + service.Key, service.Name)),
            ];
            return Task.FromResult(new Page<Service>(offset, services.Count, [.. Slice(services, offset, count)]));
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<CatalogDetail> GetServiceAsync(string playerId, string serviceRef, int offset, int count, CancellationToken cancellationToken)
    {
        this.MacOf(playerId);
        StreamingService service = await this.LoggedInAsync(ValueOf(serviceRef, "service"), serviceRef, cancellationToken);
        List<CatalogItem> items =
        [
            .. service.Lists.Select(list => new CatalogItem($"{service.Key}:{list.Key}", CatalogKind.Folder, list.Title, null, null, false, false)),
        ];
        if (service.GenresAsync is not null)
            items.Add(new CatalogItem(service.Key + ":genres", CatalogKind.Folder, "Genres", null, null, false, false));

        return new CatalogDetail(new Page<CatalogItem>(offset, items.Count, [.. Slice(items, offset, count)]));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A page of the items of a library as items of a catalog
    /// </summary>
    /// <param name="page">The page</param>
    /// <param name="item">The item of an item of the library</param>
    /// <typeparam name="T">The items of the library</typeparam>
    /// <returns>The page of items of the catalog</returns>
    private static Page<CatalogItem> ItemsOf<T>(Page<T> page, Func<T, CatalogItem> item) =>
        new Page<CatalogItem>(page.Offset, page.Total, [.. page.Items.Select(item)]);

    /// <summary>
    /// A page of a list of a streaming service as items of a catalog
    /// </summary>
    /// <param name="read">Reads the page</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="item">The item of an item of the list</param>
    /// <typeparam name="T">The items of the list</typeparam>
    /// <returns>The page of items of the catalog</returns>
    private static async Task<Page<CatalogItem>> PageOf<T>(Task<RoonResult<PartialList<T>>> read, int offset, Func<T, CatalogItem> item)
        where T : RoonObject
    {
        await using RoonResult<PartialList<T>> list = await read;
        return new Page<CatalogItem>(offset, list.Value?.TotalCount ?? 0, [.. (list.Value?.Items ?? []).Select(item)]);
    }

    /// <summary>
    /// An album as an item of a catalog, which stands for the album
    /// </summary>
    /// <param name="album">The album</param>
    /// <returns>The item</returns>
    private static CatalogItem AlbumItem(Album album) =>
        new CatalogItem(album.Ref, CatalogKind.Folder, album.Title, album.Artist, album.ImageKey, true, true, album);

    /// <summary>
    /// An album of the library or of a streaming service as an item of a catalog, which stands for the album
    /// </summary>
    /// <param name="album">The album</param>
    /// <returns>The item</returns>
    private static CatalogItem AlbumItem(AlbumLite album) => AlbumItem(AlbumOf(album));

    /// <summary>
    /// An artist of a streaming service as a folder of its albums on the service
    /// </summary>
    /// <param name="service">The key of the service</param>
    /// <param name="artist">The artist</param>
    /// <returns>The item</returns>
    private static CatalogItem ServiceArtistItem(string service, PerformerLite artist) => new CatalogItem(
        string.Create(CultureInfo.InvariantCulture, $"{service}:artist:{artist.PerformerId}"),
        CatalogKind.Folder,
        artist.Name ?? "",
        null,
        ImageKeyOf(artist.Photo ?? artist.Avatar),
        false,
        false);

    /// <summary>
    /// A track as an item of a catalog, which plays
    /// </summary>
    /// <param name="track">The track</param>
    /// <returns>The item</returns>
    private static CatalogItem TrackItem(Track track) =>
        new CatalogItem(track.Ref, CatalogKind.Content, track.Title, track.Artist, track.ImageKey, true, true);

    /// <summary>
    /// A track of the library or of a streaming service as an item of a catalog, which plays
    /// </summary>
    /// <param name="track">The track</param>
    /// <returns>The item</returns>
    private static CatalogItem TrackItem(TrackLite track) => TrackItem(TrackOf(track));

    /// <summary>
    /// A playlist of the Core or of a streaming service as a folder of its tracks, which plays
    /// </summary>
    /// <param name="playlist">The playlist</param>
    /// <returns>The item</returns>
    private static CatalogItem PlaylistItem(LuxHPA.RoonBroker.Api.Playlist playlist)
    {
        Playlist item = PlaylistOf(playlist);
        return new CatalogItem(item.Ref, CatalogKind.Folder, item.Name, playlist.CuratedBy, item.ImageKey, true, true);
    }

    /// <summary>
    /// The streaming service of <paramref name="key"/> when the Core is logged in to it
    /// </summary>
    /// <param name="key">The key of the service</param>
    /// <param name="reference">The reference that names it</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The service</returns>
    /// <exception cref="ControlException">No such service, or not logged in: <see cref="ControlErrorKind.NotFound"/></exception>
    private Task<StreamingService> LoggedInAsync(string key, string reference, CancellationToken cancellationToken) =>
        this.CallAsync((session, _) => Task.FromResult(
            s_services.FirstOrDefault(service => service.Key == key && service.LoginStatus(session) == LoginStatus.LoginSucceeded)
            ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown service {reference}")), cancellationToken);

    /// <summary>
    /// A page of a folder of the favorites: the favorite albums by title, artists by name or tracks by title of the
    /// library
    /// </summary>
    /// <param name="folderRef">The reference of the folder</param>
    /// <param name="folder">The reference after <c>favorites:</c>: <c>albums</c>, <c>artists</c> or <c>tracks</c></param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    /// <exception cref="ControlException">No such folder: <see cref="ControlErrorKind.NotFound"/></exception>
    private async Task<Page<CatalogItem>> FavoritesFolderAsync(string folderRef, string folder, int offset, int count, CancellationToken cancellationToken)
    {
        switch (folder)
        {
            case "albums":
                Page<Album> albums = await this.AlbumsAsync(
                    new AlbumQueryCriteria { Ordering = AlbumsBy(LibrarySort.Name), RequireIsFavorite = true }, offset, count, cancellationToken);
                return ItemsOf(albums, AlbumItem);
            case "artists":
                Page<Artist> artists = await this.ArtistsAsync(
                    new PerformerQueryCriteria { RequireIsFavorite = true, Ordering = new PerformerQueryOrdering { Ordering = PerformerOrdering.Name } },
                    offset,
                    count,
                    cancellationToken);
                return ItemsOf(artists, artist => new CatalogItem(artist.Ref, CatalogKind.Folder, artist.Name, null, artist.ImageKey, true, true));
            case "tracks":
                Page<Track> tracks = await this.TracksAsync(
                    new TrackQueryCriteria { RequireIsFavorite = true, Ordering = new TrackQueryOrdering { Ordering = TrackOrdering.TrackTitle } },
                    offset,
                    count,
                    cancellationToken);
                return ItemsOf(tracks, TrackItem);
            default:
                throw new ControlException(ControlErrorKind.NotFound, $"unknown folder {folderRef}");
        }
    }

    /// <summary>
    /// A page of a folder of a streaming service: one of its lists, of all genres or of one, its genres, a genre with
    /// its lists and its subgenres, or the albums of an artist
    /// </summary>
    /// <param name="service">The service</param>
    /// <param name="folderRef">The reference of the folder</param>
    /// <param name="path">The reference after the key of the service</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    private async Task<Page<CatalogItem>> ServiceFolderAsync(
        StreamingService service, string folderRef, string path, int offset, int count, CancellationToken cancellationToken)
    {
        await this.LoggedInAsync(service.Key, folderRef, cancellationToken);
        string[] parts = path.Split(':', 2);
        GenresReader? genres = service.GenresAsync;
        ServiceList list;

        if (parts[0] == "artist" && parts.Length == 2 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long performerId))
        {
            return await this.CallAsync(async (session, token) =>
            {
                await using RoonResult<IReadOnlyList<AlbumLite>> albums = await service.ArtistAlbumsAsync(session, performerId, token);
                IReadOnlyList<AlbumLite> all = albums.Value ?? [];
                return new Page<CatalogItem>(offset, all.Count, [.. Slice(all, offset, count).Select(AlbumItem)]);
            }, cancellationToken);
        }

        if (parts[0] == "genres" && parts.Length == 1 && genres is not null)
        {
            return await this.CallAsync(async (session, token) =>
            {
                List<CatalogItem> items = await GenreItemsAsync(session, service, genres, null, token);
                return new Page<CatalogItem>(offset, items.Count, [.. Slice(items, offset, count)]);
            }, cancellationToken);
        }

        if (parts[0] == "genre" && parts.Length == 2 && genres is not null)
        {
            return await this.CallAsync(async (session, token) =>
            {
                List<CatalogItem> items = new List<CatalogItem>();
                List<CatalogItem> subgenres;

                foreach (ServiceList genreList in service.Lists)
                {
                    if (genreList.TakesGenres)
                        items.Add(new CatalogItem($"{service.Key}:{genreList.Key}:{parts[1]}", CatalogKind.Folder, genreList.Title, null, null, false, false));
                }

                subgenres = await GenreItemsAsync(session, service, genres, parts[1], token);
                if (subgenres.Count > 0)
                {
                    items.Add(new CatalogItem(folderRef + ":genres", CatalogKind.Section, "Genres", null, null, false, false));
                    items.AddRange(subgenres);
                }

                return new Page<CatalogItem>(offset, items.Count, [.. Slice(items, offset, count)]);
            }, cancellationToken);
        }

        list = service.Lists.FirstOrDefault(candidate => candidate.Key == parts[0] && (parts.Length == 1 || candidate.TakesGenres))
               ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown folder {folderRef}");
        return await this.CallAsync(
            (session, token) => list.ReadAsync(session, parts.Length == 2 ? [parts[1]] : [], Math.Max(0, offset), Math.Clamp(count, 0, MaxPage), token),
            cancellationToken);
    }

    /// <summary>
    /// The genres of a streaming service under a genre, the top genres without one, as folders
    /// </summary>
    /// <param name="session">The session of the connected Core</param>
    /// <param name="service">The service</param>
    /// <param name="genres">Reads the genres of the service</param>
    /// <param name="parentId">The id of the genre; <see langword="null"/> for the top genres</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The genres</returns>
    private static async Task<List<CatalogItem>> GenreItemsAsync(
        RoonSession session, StreamingService service, GenresReader genres, string? parentId, CancellationToken cancellationToken)
    {
        await using RoonResult<IReadOnlyList<QobuzGenre>> read = await genres(session, parentId, cancellationToken);
        return
        [
            .. (read.Value ?? [])
                .Where(genre => !string.IsNullOrEmpty(genre.GenreId))
                .Select(genre => new CatalogItem($"{service.Key}:genre:{genre.GenreId}", CatalogKind.Folder, genre.Name ?? "", null, null, false, false)),
        ];
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// Reads the genres of a streaming service under a genre, the top genres without one
    /// </summary>
    /// <param name="session">The session of the connected Core</param>
    /// <param name="parentId">The id of the genre; <see langword="null"/> for the top genres</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The genres</returns>
    private delegate Task<RoonResult<IReadOnlyList<QobuzGenre>>> GenresReader(RoonSession session, string? parentId, CancellationToken cancellationToken);

    /// <summary>
    /// A streaming service of the Core
    /// </summary>
    /// <param name="Key">The key of the service in the references</param>
    /// <param name="Name">The name</param>
    /// <param name="LoginStatus">The state of the login of the Core to the service</param>
    /// <param name="Lists">Its lists, in the order of its top</param>
    /// <param name="ArtistAlbumsAsync">Reads the albums of an artist on the service</param>
    /// <param name="GenresAsync">Reads its genres; <see langword="null"/> for a service without genres</param>
    private sealed record StreamingService(
        string Key,
        string Name,
        Func<RoonSession, LoginStatus?> LoginStatus,
        IReadOnlyList<ServiceList> Lists,
        Func<RoonSession, long, CancellationToken, Task<RoonResult<IReadOnlyList<AlbumLite>>>> ArtistAlbumsAsync,
        GenresReader? GenresAsync);

    /// <summary>
    /// A list of a streaming service
    /// </summary>
    /// <param name="Key">The key of the list in the references</param>
    /// <param name="Title">The title</param>
    /// <param name="TakesGenres">The list narrows to the genres of the service</param>
    /// <param name="ReadAsync">Reads a page of the list: the session, the ids of the genres, none for all, the offset and the count</param>
    private sealed record ServiceList(
        string Key,
        string Title,
        bool TakesGenres,
        Func<RoonSession, IReadOnlyList<string>, int, int, CancellationToken, Task<Page<CatalogItem>>> ReadAsync);

    #endregion
}
