// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Sources.OpenSubsonic;

/// <summary>
/// The library of an OpenSubsonic server. The albums come in pages with their total; the artists, the genres and the
/// playlists only whole, in one answer each; the songs and what a search finds in pages without a total, which is found
/// by asking for single items further on. The lists hold the music libraries of the settings; a playlist keeps the
/// songs it has. The albums have no format: each takes the one of its first song.
/// </summary>
internal sealed class OpenSubsonicLibrary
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
    /// The key of the reference of a song
    /// </summary>
    public const string Track = "track";

    /// <summary>
    /// The key of the reference of a genre, whose id is the <see cref="TextKey"/> of its name
    /// </summary>
    public const string Genre = "genre";

    /// <summary>
    /// The key of the reference of a playlist
    /// </summary>
    public const string Playlist = "playlist";

    /// <summary>
    /// The key of the reference of an internet station
    /// </summary>
    public const string Station = "station";

    /// <summary>
    /// The items the server gives in a page at most
    /// </summary>
    private const int MaxPage = 500;

    /// <summary>
    /// The requests for the parts of one item at the same time at most
    /// </summary>
    private const int MaxReads = 4;

    /// <summary>
    /// The search that finds everything
    /// </summary>
    private const string Everything = "\"\"";

    #endregion

    #region Fields

    /// <summary>
    /// The interface of the server
    /// </summary>
    private readonly OpenSubsonicClient _client;

    /// <summary>
    /// Runs the requests with their failures as <see cref="ControlException"/>
    /// </summary>
    private readonly ServerCalls _calls;

    /// <summary>
    /// The ids of the music libraries of the settings; none for all
    /// </summary>
    private readonly IReadOnlyList<string> _chosen;

    /// <summary>
    /// The parameters that restrict a method to the music libraries of the settings
    /// </summary>
    private volatile Parameter[] _folders;

    /// <summary>
    /// What was read and holds until the library changes
    /// </summary>
    private readonly LibraryMemory _memory = new LibraryMemory();

    /// <summary>
    /// The formats of the albums read
    /// </summary>
    private readonly AlbumFormatCache _formats;

    /// <summary>
    /// The playlist read last: its pages come from one reading until it changes
    /// </summary>
    private volatile SubsonicPlaylist? _opened;

    #endregion

    #region Constructor

    /// <summary>
    /// Reads the library through <paramref name="client"/>
    /// </summary>
    /// <param name="client">The interface of the server</param>
    /// <param name="calls">Runs the requests</param>
    /// <param name="musicFolders">The ids of the music libraries to show; none for all</param>
    public OpenSubsonicLibrary(OpenSubsonicClient client, ServerCalls calls, IReadOnlyList<string> musicFolders)
    {
        this._client = client;
        this._calls = calls;
        this._chosen = musicFolders;
        this._folders = RestrictionTo(musicFolders);
        this._formats = new AlbumFormatCache(
            async (id, token) => FormatOf((await this.ReadAlbumAsync(id, token)).Song?.FirstOrDefault()));
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Forgets what was read when the library changed. The server refuses every list restricted to a music library it
    /// no longer has, and scans its files when it loses one: the lists go on with the others of the settings.
    /// </summary>
    /// <param name="status">The state of the scan</param>
    /// <param name="cancellationToken">Stops the request</param>
    public async Task TakeScanAsync(SubsonicScanStatus status, CancellationToken cancellationToken)
    {
        if (!this._memory.IsChanged(status))
            return;

        if (this._chosen.Count > 0)
        {
            HashSet<string> present =
                [.. (await this._client.GetMusicFoldersAsync(cancellationToken)).Select(folder => folder.Id)];
            string[] left = [.. this._chosen.Where(present.Contains)];
            // Without any of them the server goes on refusing: no restriction would show the libraries not chosen
            this._folders = RestrictionTo(left.Length > 0 ? left : this._chosen);
        }
        this._memory.Forget(status);
        this._formats.Clear();
        this._opened = null;
    }

    /// <summary>
    /// A page of the artists, those of the albums, by name; with a filter, those the search finds
    /// </summary>
    /// <param name="offset">The index of the first artist</param>
    /// <param name="count">Most artists returned</param>
    /// <param name="filter">The text searched; <see langword="null"/> for all</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page</returns>
    public async Task<Page<Artist>> GetArtistsAsync(
        int offset, int count, string? filter, CancellationToken cancellationToken)
    {
        return filter is null
            ? Page<SubsonicArtist>.Of(await this.ReadArtistsAsync(cancellationToken), offset, count).Map(ArtistOf)
            : await this.SearchAsync(Artist, filter, offset, count, found => found.Artist, ArtistOf, cancellationToken);
    }

    /// <summary>
    /// A page of the albums; with a filter, those the search finds
    /// </summary>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="sort">The order; <see langword="null"/> for the name</param>
    /// <param name="filter">The text searched; <see langword="null"/> for all</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page</returns>
    public Task<Page<Album>> GetAlbumsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        if (filter is not null)
            return this.SearchAsync(
                Album, filter, offset, count, found => found.Album, album => this.AlbumOf(album), cancellationToken);

        return sort switch
        {
            null or LibrarySort.Name => this.AlbumsAsync("alphabeticalByName", offset, count, cancellationToken),
            LibrarySort.Artist => this.AlbumsAsync("alphabeticalByArtist", offset, count, cancellationToken),
            LibrarySort.Added => this.AlbumsAsync("newest", offset, count, cancellationToken),
            // An album without a year has the year 0
            LibrarySort.Year => this.AlbumsAsync(
                "byYear",
                offset,
                count,
                cancellationToken,
                new Parameter("fromYear", "0"),
                new Parameter("toYear", "9999")),
            _ => throw new ControlException(
                ControlErrorKind.NotSupported, $"the server does not sort the albums by {sort}"),
        };
    }

    /// <summary>
    /// A page of a list of albums of the server
    /// </summary>
    /// <param name="type">The type of the list, as in <c>getAlbumList2</c></param>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">What the type takes</param>
    /// <returns>The page</returns>
    public async Task<Page<Album>> AlbumsAsync(
        string type, int offset, int count, CancellationToken cancellationToken, params Parameter[] parameters)
    {
        Page<SubsonicAlbum> page = await this.ReadAlbumsAsync(type, offset, count, cancellationToken, parameters);
        return page.Map(album => this.AlbumOf(album));
    }

    /// <summary>
    /// A page of the songs, in the order the server found them; with a filter, those the search finds
    /// </summary>
    /// <param name="offset">The index of the first song</param>
    /// <param name="count">Most songs returned</param>
    /// <param name="filter">The text searched; <see langword="null"/> for all</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page</returns>
    public Task<Page<Track>> GetTracksAsync(
        int offset, int count, string? filter, CancellationToken cancellationToken) =>
        this.SearchAsync(
            Track, filter ?? Everything, offset, count, found => found.Song, song => TrackOf(song), cancellationToken);

    /// <summary>
    /// A page of the genres, by name
    /// </summary>
    /// <param name="offset">The index of the first genre</param>
    /// <param name="count">Most genres returned</param>
    /// <param name="filter">The text the names hold; <see langword="null"/> for all</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page</returns>
    public async Task<Page<Genre>> GetGenresAsync(
        int offset, int count, string? filter, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> genres = await this.ReadGenresAsync(cancellationToken);
        return Page<string>.Of(Holding(genres, genre => genre, filter), offset, count).Map(GenreOf);
    }

    /// <summary>
    /// A page of the playlists, by name
    /// </summary>
    /// <param name="offset">The index of the first playlist</param>
    /// <param name="count">Most playlists returned</param>
    /// <param name="filter">The text the names hold; <see langword="null"/> for all</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The page</returns>
    public async Task<Page<Playlist>> GetPlaylistsAsync(
        int offset, int count, string? filter, CancellationToken cancellationToken)
    {
        IReadOnlyList<SubsonicPlaylist> playlists = await this.ReadPlaylistsAsync(cancellationToken);
        return Page<SubsonicPlaylist>.Of(Holding(playlists, playlist => playlist.Name, filter), offset, count)
            .Map(PlaylistOf);
    }

    /// <summary>
    /// Where each initial letter starts in the artists
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The letters</returns>
    public async Task<IReadOnlyList<IndexLetter>> GetArtistIndexAsync(CancellationToken cancellationToken) =>
        IndexOf((await this.ReadArtistsAsync(cancellationToken)).Select(artist => artist.SortName ?? artist.Name));

    /// <summary>
    /// Where each initial letter starts in the genres
    /// </summary>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The letters</returns>
    public async Task<IReadOnlyList<IndexLetter>> GetGenreIndexAsync(CancellationToken cancellationToken) =>
        IndexOf(await this.ReadGenresAsync(cancellationToken));

    /// <summary>
    /// Where each initial letter starts in the albums by title: the list is halved between two albums of different
    /// letters until the part fits a page, which costs the server as much as a single album. By artist the compilations
    /// come after the other albums, and the list has no letters.
    /// </summary>
    /// <param name="sort">The order; <see langword="null"/> for the name</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The letters</returns>
    public async Task<IReadOnlyList<IndexLetter>> GetAlbumIndexAsync(
        LibrarySort? sort, CancellationToken cancellationToken)
    {
        if (sort is not null && sort != LibrarySort.Name)
            return Array.Empty<IndexLetter>();

        return await this._memory.GetAsync<IReadOnlyList<IndexLetter>>("letters", async () =>
        {
            Page<SubsonicAlbum> first = await this.ReadAlbumsAsync("alphabeticalByName", 0, 1, cancellationToken);
            if (first.Total == 0)
                return Array.Empty<IndexLetter>();

            string title = SortTitleOf(first.Items[0]);
            int last = first.Total - 1;
            List<KeyValuePair<string, int>> counts = [new KeyValuePair<string, int>(title, 1)];
            await CountAsync(counts, 0, title, last, await TitleAtAsync(last));
            return IndexLetter.FromCounts(counts);
        });

        async Task<string> TitleAtAsync(int index) =>
            SortTitleOf((await this.ReadAlbumsAsync("alphabeticalByName", index, 1, cancellationToken)).Items[0]);

        // Counts the albums after low, up to high
        async Task CountAsync(
            List<KeyValuePair<string, int>> counts, int low, string lowTitle, int high, string highTitle)
        {
            if (GroupOf(lowTitle) == GroupOf(highTitle))
            {
                counts.Add(new KeyValuePair<string, int>(lowTitle, high - low));
            }
            else if (high - low > MaxPage)
            {
                int middle = (low + high) / 2;
                string title = await TitleAtAsync(middle);
                await CountAsync(counts, low, lowTitle, middle, title);
                await CountAsync(counts, middle, title, high, highTitle);
            }
            else
            {
                Page<SubsonicAlbum> page = await this.ReadAlbumsAsync(
                    "alphabeticalByName", low + 1, high - low, cancellationToken);
                counts.AddRange(page.Items.Select(album => new KeyValuePair<string, int>(SortTitleOf(album), 1)));
            }
        }
    }

    /// <summary>
    /// A page of a folder: the favorites of a kind, the last added first, or the albums of an artist
    /// </summary>
    /// <param name="folderRef">
    /// One of <see cref="CatalogItem.FavoriteFolders"/>, or the reference of an artist, whose folder holds its albums
    /// </param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The folder</returns>
    /// <exception cref="ControlException">No such folder: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<CatalogFolder> GetFolderAsync(
        string folderRef, int offset, int count, CancellationToken cancellationToken)
    {
        switch (folderRef)
        {
            case "favorites:albums":
                Page<Album> albums = await this.AlbumsAsync("starred", offset, count, cancellationToken);
                return new CatalogFolder(false, false, albums.Map(CatalogItem.Of));
            case "favorites:artists":
                IReadOnlyList<SubsonicArtist> artists = (await this.ReadFavoritesAsync(cancellationToken)).Artist ?? [];
                return new CatalogFolder(
                    false, false, Page<SubsonicArtist>.Of(artists, offset, count).Map(
                        artist => CatalogItem.Of(ArtistOf(artist))));
            case "favorites:tracks":
                IReadOnlyList<SubsonicSong> songs = (await this.ReadFavoritesAsync(cancellationToken)).Song ?? [];
                return new CatalogFolder(
                    false, false, Page<SubsonicSong>.Of(songs, offset, count).Map(
                        song => CatalogItem.Of(TrackOf(song))));
            default:
                ArtistDetail detail = await this.GetArtistAsync(folderRef, offset, count, cancellationToken);
                return new CatalogFolder(true, true, detail.Albums.Map(CatalogItem.Of));
        }
    }

    /// <summary>
    /// A page of the internet stations, by name
    /// </summary>
    /// <param name="offset">The index of the first station</param>
    /// <param name="count">Most stations returned</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The page</returns>
    public async Task<CatalogDetail> GetRadioAsync(int offset, int count, CancellationToken cancellationToken)
    {
        IReadOnlyList<SubsonicStation> stations = await this.ReadStationsAsync(cancellationToken);
        return new CatalogDetail(Page<SubsonicStation>.Of(stations, offset, count).Map(station => new CatalogItem(
            new LibraryRef(Station, station.Id).Term,
            CatalogKind.Station,
            station.Name ?? station.Id,
            null,
            ImageKeyOf(station.CoverArt),
            true,
            true)));
    }

    /// <summary>
    /// An internet station
    /// </summary>
    /// <param name="stationRef">The reference of the station</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The station</returns>
    /// <exception cref="ControlException">No such station: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<SubsonicStation> GetStationAsync(LibraryRef stationRef, CancellationToken cancellationToken)
    {
        return (await this.ReadStationsAsync(cancellationToken)).FirstOrDefault(station => station.Id == stationRef.Id)
            ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown item {stationRef.Term}");
    }

    /// <summary>
    /// An artist with a page of its albums, by year
    /// </summary>
    /// <param name="artistRef">The reference of the artist</param>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The artist</returns>
    /// <exception cref="ControlException">No such artist: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<ArtistDetail> GetArtistAsync(
        string artistRef, int offset, int count, CancellationToken cancellationToken)
    {
        SubsonicArtist artist = await this.ReadArtistAsync(LibraryRef.Parse(artistRef, Artist).Id, cancellationToken);
        return new ArtistDetail(
            ArtistOf(artist), Page<SubsonicAlbum>.Of(artist.Album ?? [], offset, count).Map(
                album => this.AlbumOf(album)));
    }

    /// <summary>
    /// The artist of an album with a page of its other albums
    /// </summary>
    /// <param name="albumRef">The reference of the album</param>
    /// <param name="offset">The index of the first album, among the others</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The artist and its other albums</returns>
    /// <exception cref="ControlException">
    /// No such album, or an album without artist: <see cref="ControlErrorKind.NotFound"/>
    /// </exception>
    public async Task<ArtistDetail> GetArtistAlbumsAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        SubsonicAlbum album = await this.ReadAlbumAsync(LibraryRef.Parse(albumRef, Album).Id, cancellationToken);
        string artist = LibraryRef.TermOf(Artist, album.ArtistId)
            ?? throw new ControlException(ControlErrorKind.NotFound, $"album {albumRef} has no artist");
        return (await this.GetArtistAsync(artist, 0, int.MaxValue, cancellationToken)).Without(albumRef, offset, count);
    }

    /// <summary>
    /// An album with a page of its songs in the order of the album
    /// </summary>
    /// <param name="albumRef">The reference of the album</param>
    /// <param name="offset">The index of the first song</param>
    /// <param name="count">Most songs returned</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The album</returns>
    /// <exception cref="ControlException">No such album: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<AlbumDetail> GetAlbumAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        SubsonicAlbum album = await this.ReadAlbumAsync(LibraryRef.Parse(albumRef, Album).Id, cancellationToken);
        IReadOnlyList<SubsonicSong> songs = album.Song ?? [];
        bool discs = DiscsOf(songs) > 1;
        return new AlbumDetail(
            this.AlbumOf(album, FormatOf(songs.FirstOrDefault())),
            Page<SubsonicSong>.Of(songs, offset, count).Map(song => TrackOf(song, discs)));
    }

    /// <summary>
    /// The information of an album, from its songs. The server gives a path made of the tags, not the one of the files,
    /// so the album has no folder.
    /// </summary>
    /// <param name="albumRef">The reference of the album</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The information</returns>
    /// <exception cref="ControlException">No such album: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<AlbumInfo> GetAlbumInfoAsync(string albumRef, CancellationToken cancellationToken)
    {
        SubsonicAlbum album = await this.ReadAlbumAsync(LibraryRef.Parse(albumRef, Album).Id, cancellationToken);
        IReadOnlyList<SubsonicSong> songs = album.Song ?? [];
        return AlbumInfo.FromTracks(
            Known(album.Year),
            DiscsOf(songs),
            [.. songs.Select(song => new TrackInfo(FormatOf(song), song.Duration, song.Created, null))]);
    }

    /// <summary>
    /// The formats of albums, each the one of its first song
    /// </summary>
    /// <param name="albumRefs">The references of the albums</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The formats, in the order of the references</returns>
    public Task<IReadOnlyList<AlbumFormat>> GetAlbumFormatsAsync(
        IReadOnlyList<string> albumRefs, CancellationToken cancellationToken) =>
        this._formats.GetAsync([.. albumRefs.Select(albumRef => LibraryRef.Parse(albumRef, Album))], cancellationToken);

    /// <summary>
    /// A genre with a page of its albums, by title
    /// </summary>
    /// <param name="genreRef">The reference of the genre</param>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The genre</returns>
    /// <exception cref="ControlException">
    /// The reference is not of a genre: <see cref="ControlErrorKind.NotFound"/>
    /// </exception>
    public async Task<GenreDetail> GetGenreAsync(
        string genreRef, int offset, int count, CancellationToken cancellationToken)
    {
        string genre = GenreNameOf(LibraryRef.Parse(genreRef, Genre));
        return new GenreDetail(
            GenreOf(genre), await this.AlbumsAsync(
                "byGenre", offset, count, cancellationToken, new Parameter("genre", genre)));
    }

    /// <summary>
    /// A playlist with a page of its songs
    /// </summary>
    /// <param name="playlistRef">The reference of the playlist</param>
    /// <param name="offset">The index of the first song</param>
    /// <param name="count">Most songs returned</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The playlist</returns>
    /// <exception cref="ControlException">No such playlist: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<PlaylistDetail> GetPlaylistAsync(
        string playlistRef, int offset, int count, CancellationToken cancellationToken)
    {
        SubsonicPlaylist playlist = await this.ReadPlaylistAsync(
            LibraryRef.Parse(playlistRef, Playlist), cancellationToken);
        return new PlaylistDetail(
            PlaylistOf(playlist),
            Page<SubsonicSong>.Of(playlist.Entry ?? [], offset, count).Map(song => TrackOf(song)));
    }

    /// <summary>
    /// Creates a playlist
    /// </summary>
    /// <param name="name">The name, which no other playlist has</param>
    /// <param name="songs">The ids of its songs, in order</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The playlist</returns>
    /// <exception cref="ControlException">The name is taken: <see cref="ControlErrorKind.Failed"/></exception>
    public async Task<Playlist> CreatePlaylistAsync(
        string name, IEnumerable<string> songs, CancellationToken cancellationToken)
    {
        await this.CheckFreeAsync(name, cancellationToken);
        SubsonicResult created = await this.CallAsync(
            "createPlaylist", cancellationToken, [new Parameter("name", name), .. Songs("songId", songs)]);
        return PlaylistOf(created.Response.Playlist
            ?? throw new ControlException(ControlErrorKind.Failed, "the server did not create the playlist"));
    }

    /// <summary>
    /// Changes a playlist. The server adds songs at the end and removes them by index; a song that moves takes the
    /// whole list written again.
    /// </summary>
    /// <param name="edit">The change</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <exception cref="ControlException">
    /// No such playlist or song: <see cref="ControlErrorKind.NotFound"/>; the name is taken or the user cannot change
    /// the playlist: <see cref="ControlErrorKind.Failed"/>
    /// </exception>
    public async Task EditPlaylistAsync(PlaylistEdit edit, CancellationToken cancellationToken)
    {
        LibraryRef playlist = LibraryRef.Parse(edit.PlaylistRef, Playlist);
        Parameter id = new Parameter("playlistId", playlist.Id);
        switch (edit)
        {
            case PlaylistEdit.Rename rename:
                await this.CheckFreeAsync(rename.Name, cancellationToken);
                await this.CallAsync("updatePlaylist", cancellationToken, id, new Parameter("name", rename.Name));
                break;
            case PlaylistEdit.Delete:
                await this.CallAsync("deletePlaylist", cancellationToken, new Parameter("id", playlist.Id));
                break;
            case PlaylistEdit.MoveTrack move:
                SubsonicPlaylist opened = await this.ReadPlaylistAsync(playlist, cancellationToken);
                List<string> order = [.. (opened.Entry ?? []).Select(song => song.Id)];
                if (move.From < 0 || move.From >= order.Count || move.To < 0 || move.To >= order.Count)
                    throw new ControlException(ControlErrorKind.NotFound, $"{playlist.Term} has {order.Count} tracks");
                string moved = order[move.From];
                order.RemoveAt(move.From);
                order.Insert(move.To, moved);
                await this.CallAsync("createPlaylist", cancellationToken, [id, .. Songs("songId", order)]);
                break;
            case PlaylistEdit.RemoveTrack remove:
                await this.CallAsync(
                    "updatePlaylist", cancellationToken, id, new Parameter("songIndexToRemove", $"{remove.Index}"));
                break;
            case PlaylistEdit.AddTracks add:
                IReadOnlyList<SubsonicSong> songs = await this.GetSongsAsync(
                    LibraryRef.Parse(add.Ref, Track, Album, Artist, Playlist), cancellationToken);
                await this.CallAsync(
                    "updatePlaylist", cancellationToken, [id, .. Songs("songIdToAdd", songs.Select(song => song.Id))]);
                break;
            default:
                throw new ControlException(
                    ControlErrorKind.NotSupported, $"the server does not take {edit.GetType().Name}");
        }
    }

    /// <summary>
    /// The songs of an item, in its order
    /// </summary>
    /// <param name="item">The reference of a song, an album, an artist, a genre or a playlist</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The songs</returns>
    /// <exception cref="ControlException">
    /// No such item, or without songs: <see cref="ControlErrorKind.NotFound"/>
    /// </exception>
    public async Task<IReadOnlyList<SubsonicSong>> GetSongsAsync(LibraryRef item, CancellationToken cancellationToken)
    {
        IReadOnlyList<SubsonicSong> songs;
        switch (item.Key)
        {
            case Track:
                songs = [await this.GetSongAsync(item.Id, cancellationToken)];
                break;
            case Album:
                songs = (await this.ReadAlbumAsync(item.Id, cancellationToken)).Song ?? [];
                break;
            case Artist:
                SubsonicArtist artist = await this.ReadArtistAsync(item.Id, cancellationToken);
                songs =
                [
                    .. (await EachAsync(
                        artist.Album ?? [], (album, token) => this.ReadAlbumAsync(album.Id, token), cancellationToken))
                        .SelectMany(album => album.Song ?? []),
                ];
                break;
            case Genre:
                songs = await this.ReadGenreSongsAsync(GenreNameOf(item), cancellationToken);
                break;
            default:
                songs = (await this.ReadPlaylistAsync(item, cancellationToken)).Entry ?? [];
                break;
        }
        return songs.Count > 0 ? songs : throw new ControlException(
            ControlErrorKind.NotFound, $"{item.Term} has no tracks");
    }

    /// <summary>
    /// A song
    /// </summary>
    /// <param name="id">The id of the song</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The song</returns>
    /// <exception cref="ControlException">No such song: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<SubsonicSong> GetSongAsync(string id, CancellationToken cancellationToken) =>
        (await this.CallAsync("getSong", cancellationToken, new Parameter("id", id))).Response.Song
        ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown song {id}");

    /// <summary>
    /// Runs a method, its failures as <see cref="ControlException"/>
    /// </summary>
    /// <param name="method">The name of the method</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">Its parameters</param>
    /// <returns>The answer</returns>
    public Task<SubsonicResult> CallAsync(
        string method, CancellationToken cancellationToken, params IEnumerable<Parameter> parameters) =>
        this._calls.CallAsync(token => this._client.CallAsync(method, token, parameters), cancellationToken);

    /// <summary>
    /// A song as the clients show it
    /// </summary>
    /// <param name="song">The song</param>
    /// <param name="discs">Whether its album has more discs</param>
    /// <returns>The track</returns>
    public static Track TrackOf(SubsonicSong song, bool discs = false)
    {
        // The page of an artist that has only songs on the albums of others would be empty
        bool hasPage = song.AlbumArtists?.Any(artist => artist.Id == song.ArtistId) == true;
        return new Track(
            new LibraryRef(Track, song.Id).Term,
            song.Title ?? "",
            song.Artist,
            song.Album,
            song.Duration > 0 ? song.Duration : null,
            song.Track,
            discs ? song.DiscNumber : null,
            ImageKeyOf(song.CoverArt),
            false,
            LibraryRef.TermOf(Album, song.AlbumId),
            hasPage ? LibraryRef.TermOf(Artist, song.ArtistId) : null);
    }

    /// <summary>
    /// The key of an image
    /// </summary>
    /// <param name="coverArt">The id of the image on the server, if any</param>
    /// <returns>The key; <see langword="null"/> without an image</returns>
    public static string? ImageKeyOf(string? coverArt) => string.IsNullOrEmpty(coverArt) ? null : TextKey.Of(coverArt);

    #endregion

    #region Private methods

    /// <summary>
    /// The parameters that restrict a method to music libraries
    /// </summary>
    /// <param name="folders">The ids of the libraries; none for all</param>
    /// <returns>The parameters</returns>
    private static Parameter[] RestrictionTo(IReadOnlyList<string> folders) =>
        [.. folders.Select(folder => new Parameter("musicFolderId", folder))];

    /// <summary>
    /// All the artists, in the order of the server
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The artists</returns>
    private Task<IReadOnlyList<SubsonicArtist>> ReadArtistsAsync(CancellationToken cancellationToken)
    {
        return this._memory.GetAsync<IReadOnlyList<SubsonicArtist>>("artists", async () =>
        {
            SubsonicResult result = await this.CallAsync("getArtists", cancellationToken, this._folders);
            return [.. (result.Response.Artists?.Index ?? []).SelectMany(index => index.Items ?? [])];
        });
    }

    /// <summary>
    /// The names of all the genres. The server gives those of every music library: with chosen ones, a genre stays when
    /// they have an album of it.
    /// </summary>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The names, in alphabetical order</returns>
    private Task<IReadOnlyList<string>> ReadGenresAsync(CancellationToken cancellationToken)
    {
        return this._memory.GetAsync<IReadOnlyList<string>>("genres", async () =>
        {
            SubsonicResult result = await this.CallAsync("getGenres", cancellationToken);
            List<string> genres =
            [
                // The server goes on listing the genres of songs that are gone
                .. (result.Response.Genres?.Items ?? [])
                    .Where(genre => genre.SongCount != 0)
                    .Select(genre => genre.Value)
                    .OfType<string>()
                    .Order(StringComparer.OrdinalIgnoreCase),
            ];
            if (this._folders.Length == 0)
                return genres;

            IReadOnlyList<Page<SubsonicAlbum>> albums = await EachAsync(
                genres,
                (genre, token) => this.ReadAlbumsAsync("byGenre", 0, 0, token, new Parameter("genre", genre)),
                cancellationToken);
            return [.. genres.Where((_, index) => albums[index].Total > 0)];
        });
    }

    /// <summary>
    /// All the songs of a genre
    /// </summary>
    /// <param name="genre">The name of the genre</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The songs, in the order of the server</returns>
    private async Task<IReadOnlyList<SubsonicSong>> ReadGenreSongsAsync(
        string genre, CancellationToken cancellationToken)
    {
        List<SubsonicSong> songs = new List<SubsonicSong>();
        IReadOnlyList<SubsonicSong> page;
        do
        {
            SubsonicResult result = await this.CallAsync(
                "getSongsByGenre",
                cancellationToken,
                [
                    new Parameter("genre", genre),
                    new Parameter("count", $"{MaxPage}"),
                    new Parameter("offset", $"{songs.Count}"),
                    .. this._folders,
                ]);
            page = result.Response.SongsByGenre?.Items ?? [];
            songs.AddRange(page);
        }
        while (page.Count == MaxPage);

        return songs;
    }

    /// <summary>
    /// A page of a list of albums of the server
    /// </summary>
    /// <param name="type">The type of the list</param>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned; none for the total alone</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">What the type takes</param>
    /// <returns>The page</returns>
    private async Task<Page<SubsonicAlbum>> ReadAlbumsAsync(
        string type, int offset, int count, CancellationToken cancellationToken, params Parameter[] parameters)
    {
        SubsonicResult result = await this.CallAsync(
            "getAlbumList2",
            cancellationToken,
            [
                new Parameter("type", type),
                new Parameter("size", $"{count}"),
                new Parameter("offset", $"{offset}"),
                .. parameters,
                .. this._folders,
            ]);
        IReadOnlyList<SubsonicAlbum> albums = result.Response.AlbumList2?.Items ?? [];
        return new Page<SubsonicAlbum>(offset, result.Total ?? offset + albums.Count, albums);
    }

    /// <summary>
    /// An album with its songs
    /// </summary>
    /// <param name="id">The id of the album</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The album</returns>
    private async Task<SubsonicAlbum> ReadAlbumAsync(string id, CancellationToken cancellationToken) =>
        (await this.CallAsync("getAlbum", cancellationToken, new Parameter("id", id))).Response.Album
        ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown album {id}");

    /// <summary>
    /// An artist with its albums. The server gives those of every music library: with chosen ones, the albums stay that
    /// a search of the name of the artist finds in them.
    /// </summary>
    /// <param name="id">The id of the artist</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The artist</returns>
    private async Task<SubsonicArtist> ReadArtistAsync(string id, CancellationToken cancellationToken)
    {
        SubsonicResult result = await this.CallAsync("getArtist", cancellationToken, new Parameter("id", id));
        SubsonicArtist artist = result.Response.Artist
            ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown artist {id}");
        if (this._folders.Length == 0 || artist.Album is null || artist.Album.Count == 0)
            return artist;

        HashSet<string> chosen = new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<SubsonicAlbum> page;
        int read = 0;
        do
        {
            page = (await this.FindAsync(Album, artist.Name ?? "", read, MaxPage, cancellationToken)).Album ?? [];
            chosen.UnionWith(page.Select(album => album.Id));
            read += page.Count;
        }
        while (page.Count == MaxPage);
        return artist with { Album = [.. artist.Album.Where(album => chosen.Contains(album.Id))] };
    }

    /// <summary>
    /// The favorites of the user
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The artists and the songs, the last added first</returns>
    private async Task<SubsonicItems> ReadFavoritesAsync(CancellationToken cancellationToken) =>
        (await this.CallAsync("getStarred2", cancellationToken, this._folders)).Response.Starred2
        ?? new SubsonicItems();

    /// <summary>
    /// The playlists the user sees
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The playlists, by name</returns>
    private async Task<IReadOnlyList<SubsonicPlaylist>> ReadPlaylistsAsync(CancellationToken cancellationToken) =>
        (await this.CallAsync("getPlaylists", cancellationToken)).Response.Playlists?.Items ?? [];

    /// <summary>
    /// A playlist with its songs, read again when the list of the playlists tells that it changed
    /// </summary>
    /// <param name="playlist">The reference of the playlist</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The playlist</returns>
    private async Task<SubsonicPlaylist> ReadPlaylistAsync(LibraryRef playlist, CancellationToken cancellationToken)
    {
        SubsonicPlaylist? opened = this._opened;
        if (opened?.Id == playlist.Id && opened.Changed is not null
            && (await this.ReadPlaylistsAsync(cancellationToken)).Any(
                known => known.Id == playlist.Id && known.Changed == opened.Changed))
            return opened;

        SubsonicResult result = await this.CallAsync(
            "getPlaylist", cancellationToken, new Parameter("id", playlist.Id));
        opened = result.Response.Playlist
            ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown item {playlist.Term}");
        this._opened = opened;
        return opened;
    }

    /// <summary>
    /// The internet stations
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The stations, by name</returns>
    private async Task<IReadOnlyList<SubsonicStation>> ReadStationsAsync(CancellationToken cancellationToken) =>
        (await this.CallAsync("getInternetRadioStations", cancellationToken)).Response.InternetRadioStations?.Items
        ?? [];

    /// <summary>
    /// Refuses the name of another playlist, which the server would take
    /// </summary>
    /// <param name="name">The name</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <exception cref="ControlException">The name is taken: <see cref="ControlErrorKind.Failed"/></exception>
    private async Task CheckFreeAsync(string name, CancellationToken cancellationToken)
    {
        if ((await this.ReadPlaylistsAsync(cancellationToken)).Any(playlist => playlist.Name == name))
            throw new ControlException(ControlErrorKind.Failed, $"a playlist named {name} exists");
    }

    /// <summary>
    /// Searches one kind of items
    /// </summary>
    /// <param name="kind">The key of the references of the items</param>
    /// <param name="text">The text searched</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items found</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The items</returns>
    private async Task<SubsonicItems> FindAsync(
        string kind, string text, int offset, int count, CancellationToken cancellationToken)
    {
        SubsonicResult result = await this.CallAsync(
            "search3",
            cancellationToken,
            [
                new Parameter("query", text),
                new Parameter("artistCount", kind == Artist ? $"{count}" : "0"),
                new Parameter("artistOffset", $"{offset}"),
                new Parameter("albumCount", kind == Album ? $"{count}" : "0"),
                new Parameter("albumOffset", $"{offset}"),
                new Parameter("songCount", kind == Track ? $"{count}" : "0"),
                new Parameter("songOffset", $"{offset}"),
                .. this._folders,
            ]);
        return result.Response.SearchResult3 ?? new SubsonicItems();
    }

    /// <summary>
    /// A page of what a search finds, with the total the server does not tell: the last page has it, and the others
    /// take it from the first item that is missing, found once by doubling and halving its index until a page holds it
    /// </summary>
    /// <typeparam name="TFound">What the server finds</typeparam>
    /// <typeparam name="T">What the page holds</typeparam>
    /// <param name="kind">The key of the references of the items</param>
    /// <param name="text">The text searched</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="items">The items among those found</param>
    /// <param name="map">The item of the page</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page</returns>
    private async Task<Page<T>> SearchAsync<TFound, T>(
        string kind,
        string text,
        int offset,
        int count,
        Func<SubsonicItems, IReadOnlyList<TFound>?> items,
        Func<TFound, T> map,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<TFound> found = items(await this.FindAsync(kind, text, offset, count, cancellationToken)) ?? [];
        int known = found.Count > 0 ? offset + found.Count : 0;
        int total = found.Count < count && (found.Count > 0 || offset == 0)
            ? known
            : await this._memory.GetAsync($"total:{kind}:{text}", CountAsync);
        return new Page<TFound>(offset, total, found).Map(map);

        async Task<int> CountAsync()
        {
            // The items before low exist, the one before high does not
            int low = known;
            int high = low + MaxPage;
            while (await CountAtAsync(high - 1, 1) > 0)
            {
                low = high;
                high *= 2;
            }
            while (high - low > MaxPage)
            {
                int middle = low + (high - low) / 2;
                if (await CountAtAsync(middle - 1, 1) > 0)
                    low = middle;
                else
                    high = middle;
            }
            return low + await CountAtAsync(low, high - low);
        }

        async Task<int> CountAtAsync(int index, int most) =>
            items(await this.FindAsync(kind, text, index, most, cancellationToken))?.Count ?? 0;
    }

    /// <summary>
    /// Reads something of each item, a few at a time
    /// </summary>
    /// <typeparam name="T">The items</typeparam>
    /// <typeparam name="TResult">What is read</typeparam>
    /// <param name="items">The items</param>
    /// <param name="read">Reads an item</param>
    /// <param name="cancellationToken">Stops the readings</param>
    /// <returns>What was read, in the order of the items</returns>
    private static async Task<IReadOnlyList<TResult>> EachAsync<T, TResult>(
        IReadOnlyList<T> items, Func<T, CancellationToken, Task<TResult>> read, CancellationToken cancellationToken)
    {
        TResult[] results = new TResult[items.Count];
        ParallelOptions options = new ParallelOptions
        {
            MaxDegreeOfParallelism = MaxReads,
            CancellationToken = cancellationToken,
        };
        await Parallel.ForAsync(
            0, items.Count, options, async (index, token) => results[index] = await read(items[index], token));
        return results;
    }

    /// <summary>
    /// The items whose name holds a text
    /// </summary>
    /// <typeparam name="T">The items</typeparam>
    /// <param name="items">The items</param>
    /// <param name="name">The name of an item</param>
    /// <param name="filter">The text; <see langword="null"/> for all the items</param>
    /// <returns>The items</returns>
    private static IReadOnlyList<T> Holding<T>(IReadOnlyList<T> items, Func<T, string?> name, string? filter) =>
        filter is null
            ? items
            : [.. items.Where(item => name(item)?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true)];

    /// <summary>
    /// Where each initial letter starts in a list of names
    /// </summary>
    /// <param name="names">The names the list is sorted by</param>
    /// <returns>The letters</returns>
    private static IReadOnlyList<IndexLetter> IndexOf(IEnumerable<string?> names) =>
        IndexLetter.FromCounts(names.Select(name => new KeyValuePair<string, int>(name ?? "", 1)));

    /// <summary>
    /// The title an album is sorted by
    /// </summary>
    /// <param name="album">The album</param>
    /// <returns>The title</returns>
    private static string SortTitleOf(SubsonicAlbum album) => album.SortName ?? album.Name ?? "";

    /// <summary>
    /// The part of a sorted list a title is in: the titles between two of the same part have the same letter
    /// </summary>
    /// <param name="title">The title</param>
    /// <returns>The letter, or one character for all the titles before A and one for all those after Z</returns>
    private static char GroupOf(string title)
    {
        char first = title.Length > 0 ? char.ToLowerInvariant(title[0]) : char.MinValue;
        return first < 'a' ? char.MinValue : first > 'z' ? char.MaxValue : first;
    }

    /// <summary>
    /// The parameters of a list of songs
    /// </summary>
    /// <param name="name">The name of the parameter</param>
    /// <param name="ids">The ids of the songs</param>
    /// <returns>The parameters</returns>
    private static IEnumerable<Parameter> Songs(
        string name, IEnumerable<string> ids) => ids.Select(id => new Parameter(name, id));

    /// <summary>
    /// An artist as the clients show it
    /// </summary>
    /// <param name="artist">The artist</param>
    /// <returns>The artist</returns>
    private static Artist ArtistOf(SubsonicArtist artist) =>
        new Artist(new LibraryRef(Artist, artist.Id).Term, artist.Name ?? "", ImageKeyOf(artist.CoverArt), false);

    /// <summary>
    /// An album as the clients show it
    /// </summary>
    /// <param name="album">The album</param>
    /// <param name="format">Its format; <see langword="null"/> for the one read before, if any</param>
    /// <returns>The album</returns>
    private Album AlbumOf(SubsonicAlbum album, TrackFormat? format = null)
    {
        format ??= this._formats.Known(album.Id);
        return new Album(
            new LibraryRef(Album, album.Id).Term,
            album.Name ?? "",
            album.Artist,
            Known(album.Year),
            ImageKeyOf(album.CoverArt),
            false,
            ArtistRef: LibraryRef.TermOf(Artist, album.ArtistId),
            Codec: format?.Codec,
            SampleRate: format?.SampleRate,
            BitDepth: format?.BitDepth);
    }

    /// <summary>
    /// A genre as the clients show it
    /// </summary>
    /// <param name="name">The name of the genre</param>
    /// <returns>The genre</returns>
    private static Genre GenreOf(string name) => new Genre(new LibraryRef(Genre, TextKey.Of(name)).Term, name, false);

    /// <summary>
    /// The name of a genre
    /// </summary>
    /// <param name="genre">The reference of the genre</param>
    /// <returns>The name</returns>
    private static string GenreNameOf(LibraryRef genre) =>
        TextKey.TextOf(genre.Id) ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown item {genre.Term}");

    /// <summary>
    /// A playlist as the clients show it
    /// </summary>
    /// <param name="playlist">The playlist</param>
    /// <returns>The playlist</returns>
    private static Playlist PlaylistOf(SubsonicPlaylist playlist) => new Playlist(
        new LibraryRef(Playlist, playlist.Id).Term,
        playlist.Name ?? "",
        playlist.SongCount,
        ImageKeyOf(playlist.CoverArt),
        playlist.Readonly != true,
        false);

    /// <summary>
    /// The format of a song. The server tells the extension of the file: an MPEG-4 file with bits per sample is ALAC,
    /// one without is AAC.
    /// </summary>
    /// <param name="song">The song, if any</param>
    /// <returns>The format</returns>
    private static TrackFormat FormatOf(SubsonicSong? song)
    {
        int? depth = Known(song?.BitDepth);
        string? codec = song?.Suffix?.ToUpperInvariant() switch
        {
            "M4A" or "MP4" => depth.HasValue ? "ALAC" : "AAC",
            "AIF" => "AIFF",
            "WV" => "WAVPACK",
            string suffix => suffix,
            null => null,
        };
        return new TrackFormat(codec, Known(song?.SamplingRate), depth);
    }

    /// <summary>
    /// The number of discs of an album
    /// </summary>
    /// <param name="songs">The songs of the album</param>
    /// <returns>The number; <see langword="null"/> when the songs do not tell their disc</returns>
    private static int? DiscsOf(IReadOnlyList<SubsonicSong> songs) =>
        Known(songs.Select(song => song.DiscNumber).OfType<int>().Distinct().Count());

    /// <summary>
    /// A number the server gives as 0 when it does not have it
    /// </summary>
    /// <param name="value">The number</param>
    /// <returns>The number; <see langword="null"/> for 0</returns>
    private static int? Known(int? value) => value > 0 ? value : null;

    #endregion
}
