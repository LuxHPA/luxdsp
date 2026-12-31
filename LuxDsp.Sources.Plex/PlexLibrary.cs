// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;
using System.Net;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Sources.Plex;

/// <summary>
/// The library of a Plex server. The lists come in pages with their totals, sorted by the server, and hold the music
/// libraries of the settings; a playlist keeps the tracks it has. The albums have no format: each takes the one of its
/// first track.
/// </summary>
internal sealed class PlexLibrary : IServerLibrary
{
    #region Constants

    /// <summary>
    /// The rating that stands for the heart, five stars
    /// </summary>
    public const double FavoriteRating = 10;

    /// <summary>
    /// The order of the names. The id parts the items with the same name, so that a list has one order.
    /// </summary>
    private const string ByName = "titleSort,id";

    /// <summary>
    /// The order of the dates the items were added, newest first
    /// </summary>
    private const string ByAdded = "addedAt:desc," + ByName;

    /// <summary>
    /// The order of the plays, most played first
    /// </summary>
    private const string ByPlays = "viewCount:desc," + ByName;

    /// <summary>
    /// The order of the tracks of an album, with its discs
    /// </summary>
    private const string InAlbum = "album.titleSort,album.year,album.id,track.absoluteIndex,id";

    /// <summary>
    /// The most albums similar to another one
    /// </summary>
    private const int MaxSimilar = 50;

    /// <summary>
    /// The most tracks of a radio
    /// </summary>
    private const int MaxRadio = 200;

    /// <summary>
    /// The items named in a request, whose ids go in its address
    /// </summary>
    public const int MaxIds = 500;

    #endregion

    #region Static fields

    /// <summary>
    /// The letters the server counts apart although it sorts their names among those of another letter
    /// </summary>
    private static readonly Dictionary<string, string> s_sortedAs = new Dictionary<string, string>
    {
        ["Đ"] = "D",
        ["Ə"] = "E",
        ["Ƒ"] = "F",
        ["Ħ"] = "H",
        ["Ł"] = "L",
        ["Ŋ"] = "N",
        ["Œ"] = "O",
        ["Ŧ"] = "T",
        ["Ȝ"] = "Y",
    };

    #endregion

    #region Fields

    /// <summary>
    /// The interface of the server
    /// </summary>
    private readonly PlexClient _client;

    /// <summary>
    /// Runs the requests with their failures as <see cref="ControlException"/>
    /// </summary>
    private readonly ServerCalls _calls;

    /// <summary>
    /// What begins the address the server knows its items by
    /// </summary>
    private readonly string _items;

    /// <summary>
    /// What was read and holds until the library changes
    /// </summary>
    private readonly LibraryMemory _memory = new LibraryMemory();

    /// <summary>
    /// The lists of the server
    /// </summary>
    private readonly PlexLists _lists;

    /// <summary>
    /// The formats of the albums read
    /// </summary>
    private readonly AlbumFormatCache _formats;

    /// <summary>
    /// The music libraries as they were last told
    /// </summary>
    private IReadOnlyList<PlexDirectory> _libraries = [];

    #endregion

    #region Constructor

    /// <summary>
    /// Reads the library through <paramref name="client"/>
    /// </summary>
    /// <param name="client">The interface of the server</param>
    /// <param name="calls">Runs the requests</param>
    /// <param name="settings">The settings, with the music libraries to show</param>
    public PlexLibrary(PlexClient client, ServerCalls calls, PlexSourceSettings settings)
    {
        this._client = client;
        this._calls = calls;
        this._items = $"server://{settings.Server.Id}/com.plexapp.plugins.library/library/metadata/";
        this._lists = new PlexLists(
            client, calls, [.. settings.MusicFolders.Select(folder => folder.Id)], this._memory);
        this._formats = new AlbumFormatCache(async (id, token) =>
        {
            Page<PlexItem> tracks = await this._lists.ReadAsync($"library/metadata/{id}/children", 0, 1, token);
            return await this.ReadFormatAsync(tracks.Items, token);
        });
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Takes the music libraries of the server, and forgets what was read when they changed
    /// </summary>
    /// <param name="libraries">The libraries</param>
    public void Take(IReadOnlyList<PlexDirectory> libraries)
    {
        if (libraries.SequenceEqual(this._libraries))
            return;

        this._libraries = libraries;
        this._memory.Forget();
        this._formats.Clear();
    }

    /// <inheritdoc/>
    public async Task<Page<Artist>> GetArtistsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        string order = sort switch
        {
            null or LibrarySort.Name => ByName,
            LibrarySort.Added => ByAdded,
            LibrarySort.MostPlayed => ByPlays,
            _ => throw LibraryLists.NotSorted(sort),
        };
        return (await this.ReadAsync(PlexList.Artists, order, filter, offset, count, cancellationToken)).Map(ArtistOf);
    }

    /// <inheritdoc/>
    public async Task<Page<Album>> GetAlbumsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        string order = sort switch
        {
            null or LibrarySort.Name => ByName,
            LibrarySort.Artist => $"artist.titleSort,{ByName}",
            LibrarySort.Year => $"year,{ByName}",
            LibrarySort.Added => ByAdded,
            LibrarySort.MostPlayed => ByPlays,
            _ => throw LibraryLists.NotSorted(sort),
        };
        return (await this.ReadAsync(PlexList.Albums, order, filter, offset, count, cancellationToken))
            .Map(album => this.AlbumOf(album));
    }

    /// <inheritdoc/>
    public async Task<Page<Track>> GetTracksAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        string order = sort switch
        {
            null or LibrarySort.Name => ByName,
            LibrarySort.Artist => $"artist.titleSort,{ByName}",
            LibrarySort.Album => InAlbum,
            LibrarySort.Year => $"album.year,{ByName}",
            LibrarySort.Added => ByAdded,
            LibrarySort.MostPlayed => ByPlays,
            _ => throw LibraryLists.NotSorted(sort),
        };
        return (await this.ReadAsync(PlexList.Tracks, order, filter, offset, count, cancellationToken))
            .Map(track => TrackOf(track));
    }

    /// <inheritdoc/>
    public async Task<Page<Genre>> GetGenresAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        Page<PlexDirectory>.Of(
            LibraryLists.Holding(await this.ReadGenresAsync(cancellationToken), genre => genre.Title, filter),
            offset,
            count).Map(GenreOf);

    /// <inheritdoc/>
    public async Task<Page<Playlist>> GetPlaylistsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        string order = sort switch
        {
            null or LibrarySort.Name => ByName,
            LibrarySort.Added => ByAdded,
            _ => throw LibraryLists.NotSorted(sort),
        };
        if (filter is not null && !IsSearched(filter))
            return new Page<Playlist>(offset, 0, []);

        return (await this._lists.ReadAsync(
            "playlists",
            offset,
            count,
            cancellationToken,
            [
                new Parameter("playlistType", "audio"),
                new Parameter("sort", order),
                .. filter is null ? [] : (Parameter[])[TitleOf(filter)],
            ])).Map(PlaylistOf);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetArtistIndexAsync(
        LibrarySort? sort, CancellationToken cancellationToken) =>
        this.ReadLettersAsync(PlexList.Artists, sort, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetAlbumIndexAsync(
        LibrarySort? sort, CancellationToken cancellationToken) =>
        this.ReadLettersAsync(PlexList.Albums, sort, cancellationToken);

    /// <inheritdoc/>
    public async Task<IReadOnlyList<IndexLetter>> GetGenreIndexAsync(
        LibrarySort? sort, CancellationToken cancellationToken) =>
        LibraryLists.LettersOf((await this.ReadGenresAsync(cancellationToken)).Select(genre => genre.Title));

    /// <inheritdoc/>
    public Task<Page<Album>> GetRecentlyPlayedAsync(int offset, int count, CancellationToken cancellationToken) =>
        this.ReadAlbumsAsync(
            new PlexList(PlexList.Albums, "lastViewedAt:desc,id", new Parameter("viewCount>", "1")),
            offset,
            count,
            cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> GetFavoriteAlbumsAsync(int offset, int count, CancellationToken cancellationToken) =>
        this.ReadAlbumsAsync(FavoritesOf(PlexList.Albums), offset, count, cancellationToken);

    /// <inheritdoc/>
    public async Task<Page<Artist>> GetFavoriteArtistsAsync(
        int offset, int count, CancellationToken cancellationToken) =>
        (await this._lists.ReadAsync(FavoritesOf(PlexList.Artists), offset, count, cancellationToken)).Map(ArtistOf);

    /// <inheritdoc/>
    public async Task<Page<Track>> GetFavoriteTracksAsync(int offset, int count, CancellationToken cancellationToken) =>
        (await this._lists.ReadAsync(FavoritesOf(PlexList.Tracks), offset, count, cancellationToken))
        .Map(track => TrackOf(track));

    /// <inheritdoc/>
    public async Task<ArtistDetail> GetArtistAsync(
        string artistRef, int offset, int count, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(artistRef, LibraryKeys.Artist));
        return await this.ReadArtistAsync(id, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<ArtistDetail> GetArtistAlbumsAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(albumRef, LibraryKeys.Album));
        PlexItem album = await this.GetItemAsync(id, cancellationToken);
        string artistId = album.ParentRatingKey
            ?? throw LibraryLists.NoArtist(albumRef);
        return await this.ReadArtistAsync(
            artistId, offset, count, cancellationToken, new Parameter("id!", id));
    }

    /// <inheritdoc/>
    public async Task<AlbumDetail> GetAlbumAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(albumRef, LibraryKeys.Album));
        PlexItem album = await this.GetItemAsync(id, cancellationToken);
        IReadOnlyList<PlexItem> tracks = await this.ReadAlbumAsync(id, cancellationToken);
        bool discs = LibraryLists.DiscsOf(tracks.Select(track => track.ParentIndex)) > 1;
        return new AlbumDetail(
            this.AlbumOf(album, await this.ReadFormatAsync(tracks, cancellationToken)),
            Page<PlexItem>.Of(tracks, offset, count).Map(track => TrackOf(track, discs)));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The server finds them from the sound of the tracks, with Plex Pass: without it there are none
    /// </remarks>
    public async Task<Page<Album>> GetSimilarAlbumsAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(albumRef, LibraryKeys.Album));
        IReadOnlyList<PlexItem> similar = await this._memory.GetAsync<IReadOnlyList<PlexItem>>(
            $"similar:{id}",
            async () =>
            {
                PlexItem album = await this.GetItemAsync(id, cancellationToken);
                IReadOnlyList<PlexItem> near = await this.ReadNearestAsync(id, MaxSimilar, cancellationToken);
                // The page of the album already has the others of its artist
                return [.. near.Where(other => other.ParentRatingKey != album.ParentRatingKey)];
            });
        return Page<PlexItem>.Of(similar, offset, count).Map(album => this.AlbumOf(album));
    }

    /// <inheritdoc/>
    public async Task<AlbumInfo> GetAlbumInfoAsync(string albumRef, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(albumRef, LibraryKeys.Album));
        PlexItem album = await this.GetItemAsync(id, cancellationToken);
        IReadOnlyList<PlexItem> tracks = await this.ReadAlbumAsync(id, cancellationToken);
        // The tracks tell their streams only when they are asked by their ids
        IReadOnlyList<PlexItem[]> whole = await LibraryLists.EachAsync(
            [.. tracks.Chunk(MaxIds)], (part, token) => this.ReadStreamsAsync(part, token), cancellationToken);
        return AlbumInfo.FromTracks(
            album.Year,
            LibraryLists.DiscsOf(tracks.Select(track => track.ParentIndex)),
            [
                .. whole.SelectMany(part => part).Select(track => new TrackInfo(
                    FormatOf(track),
                    SecondsOf(track),
                    track.AddedAt is long added ? DateTimeOffset.FromUnixTimeSeconds(added) : null,
                    track.File?.File)),
            ]);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<AlbumFormat>> GetAlbumFormatsAsync(
        IReadOnlyList<string> albumRefs, CancellationToken cancellationToken) =>
        this._formats.GetAsync(
            [
                .. albumRefs.Select(albumRef => new LibraryRef(
                    LibraryKeys.Album, IdOf(LibraryRef.Parse(albumRef, LibraryKeys.Album)))),
            ],
            cancellationToken);

    /// <inheritdoc/>
    public async Task<GenreDetail> GetGenreAsync(
        string genreRef, int offset, int count, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(genreRef, LibraryKeys.Genre));
        PlexDirectory genre = (await this.ReadGenresAsync(cancellationToken)).FirstOrDefault(genre => genre.Key == id)
            ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown genre {genreRef}");
        return new GenreDetail(GenreOf(genre), await this.ReadAlbumsAsync(
            new PlexList(PlexList.Albums, ByName, new Parameter("genre", id)), offset, count, cancellationToken));
    }

    /// <inheritdoc/>
    public async Task<PlaylistDetail> GetPlaylistAsync(
        string playlistRef, int offset, int count, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(playlistRef, LibraryKeys.Playlist));
        PlexItem playlist = await this.ReadOneAsync($"playlists/{id}", cancellationToken);
        Page<PlexItem> tracks = await this._lists.ReadAsync(EntriesOf(id), offset, count, cancellationToken);
        return new PlaylistDetail(PlaylistOf(playlist), tracks.Map(track => TrackOf(track)));
    }

    /// <inheritdoc/>
    /// <remarks>The server keeps a track once: the tracks that repeat in the list are left out</remarks>
    public async Task<Playlist> CreatePlaylistAsync(
        string name, IReadOnlyList<Track> tracks, CancellationToken cancellationToken)
    {
        string[] ids = [.. tracks.Select(TrackIdOf)];
        PlexContainer created = await this._calls.CallAsync(
            token => this._client.CreateAsync(
                "playlists",
                token,
                new Parameter("type", "audio"),
                new Parameter("title", name),
                new Parameter("smart", "0"),
                this.UriOf(ids.Take(MaxIds))),
            cancellationToken);
        PlexItem playlist = created.Metadata?.FirstOrDefault()
            ?? throw new ControlException(ControlErrorKind.Failed, $"Plex did not create the playlist {name}");
        await this.AddAsync(playlist.RatingKey, ids.Skip(MaxIds), cancellationToken);
        return PlaylistOf(playlist with { LeafCount = ids.Distinct().Count() });
    }

    /// <inheritdoc/>
    /// <remarks>The server keeps a track once: adding it again changes nothing</remarks>
    public async Task EditPlaylistAsync(PlaylistEdit edit, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(edit.PlaylistRef, LibraryKeys.Playlist));
        switch (edit)
        {
            case PlaylistEdit.Rename rename:
                await this._calls.SendAsync(
                    this._client,
                    HttpMethod.Put,
                    $"playlists/{id}",
                    cancellationToken,
                    new Parameter("title", rename.Name));
                break;
            case PlaylistEdit.Delete:
                await this._calls.SendAsync(this._client, HttpMethod.Delete, $"playlists/{id}", cancellationToken);
                break;
            case PlaylistEdit.MoveTrack move:
                long moved = await this.EntryAtAsync(id, move.From, cancellationToken);
                // The server takes the track to follow, and none for the first place
                int before = move.To > move.From ? move.To : move.To - 1;
                Parameter[] after = before < 0
                    ? []
                    : [new Parameter("after", $"{await this.EntryAtAsync(id, before, cancellationToken)}")];
                await this._calls.SendAsync(
                    this._client, HttpMethod.Put, $"{EntriesOf(id)}/{moved}/move", cancellationToken, after);
                break;
            case PlaylistEdit.RemoveTrack remove:
                long removed = await this.EntryAtAsync(id, remove.Index, cancellationToken);
                await this._calls.SendAsync(
                    this._client, HttpMethod.Delete, $"{EntriesOf(id)}/{removed}", cancellationToken);
                break;
            case PlaylistEdit.AddTracks add:
                IReadOnlyList<PlexItem> tracks = await this.GetTracksAsync(
                    LibraryKeys.ParseAdded(add), cancellationToken);
                await this.AddAsync(id, tracks.Select(track => track.RatingKey), cancellationToken);
                break;
            default:
                throw LibraryLists.NotEdited(edit);
        }
    }

    /// <summary>
    /// The tracks of an item, in its order
    /// </summary>
    /// <param name="item">The reference of a track, an album, an artist, a genre or a playlist</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The tracks</returns>
    /// <exception cref="ControlException">
    /// No such item, or without tracks: <see cref="ControlErrorKind.NotFound"/>
    /// </exception>
    public async Task<IReadOnlyList<PlexItem>> GetTracksAsync(LibraryRef item, CancellationToken cancellationToken)
    {
        string id = IdOf(item);
        IReadOnlyList<PlexItem> tracks = item.Key switch
        {
            LibraryKeys.Track => [await this.GetItemAsync(id, cancellationToken)],
            LibraryKeys.Album => await this.ReadAlbumAsync(id, cancellationToken),
            LibraryKeys.Artist => await this._lists.ReadAllAsync(
                new PlexList(PlexList.Tracks, $"album.year:asc,{InAlbum}", new Parameter("artist.id", id)),
                cancellationToken),
            LibraryKeys.Genre => await this._lists.ReadAllAsync(
                new PlexList(PlexList.Tracks, InAlbum, new Parameter("album.genre", id)), cancellationToken),
            _ => await this._lists.ReadAllAsync(EntriesOf(id), cancellationToken),
        };
        return LibraryLists.NotEmpty(item, tracks);
    }

    /// <summary>
    /// The radio of a track: the track, and then those of its station; without one the tracks that sound like it,
    /// which as the station the server finds with Plex Pass, and without them tracks of the libraries at random
    /// </summary>
    /// <param name="trackRef">The reference of the track</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The tracks</returns>
    public async Task<IReadOnlyList<PlexItem>> GetStationAsync(string trackRef, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(trackRef, LibraryKeys.Track));
        PlexItem track = await this.GetItemAsync(id, cancellationToken);
        string station = $"{this._items}{id}/station/{Guid.NewGuid()}?type={PlexList.Tracks}";
        IReadOnlyList<PlexItem> others = await this.ReadOfferedAsync(
            client => client.CreateAsync(
                "playQueues", cancellationToken, new Parameter("type", "audio"), new Parameter("uri", station)),
            cancellationToken);
        if (others.All(other => other.RatingKey == id))
            others = await this.ReadNearestAsync(id, MaxRadio, cancellationToken);
        if (others.All(other => other.RatingKey == id))
            others = await this._lists.PickTracksAsync(MaxRadio, cancellationToken);
        return [track, .. others.Where(other => other.RatingKey != id).Take(MaxRadio)];
    }

    /// <summary>
    /// An item
    /// </summary>
    /// <param name="id">The id</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The item</returns>
    /// <exception cref="ControlException">No such item: <see cref="ControlErrorKind.NotFound"/></exception>
    public Task<PlexItem> GetItemAsync(string id, CancellationToken cancellationToken) =>
        this.ReadOneAsync($"library/metadata/{id}", cancellationToken);

    /// <summary>
    /// A track as the clients show it
    /// </summary>
    /// <param name="track">The track</param>
    /// <param name="discs">Whether its album has more discs</param>
    /// <returns>The track</returns>
    public static Track TrackOf(PlexItem track, bool discs = false) => new Track(
        new LibraryRef(LibraryKeys.Track, track.RatingKey).Term,
        track.Title ?? "",
        track.OriginalTitle ?? track.GrandparentTitle,
        track.ParentTitle,
        SecondsOf(track),
        track.Index,
        discs ? track.ParentIndex : null,
        ImageKeyOf(track.Thumb ?? track.ParentThumb ?? track.GrandparentThumb),
        true,
        LibraryRef.TermOf(LibraryKeys.Album, track.ParentRatingKey),
        // The server has a page only for the artist of the album
        track.OriginalTitle is null || track.OriginalTitle == track.GrandparentTitle
            ? LibraryRef.TermOf(LibraryKeys.Artist, track.GrandparentRatingKey)
            : null);

    /// <summary>
    /// The id of a track of a queue on the server
    /// </summary>
    /// <param name="track">The track</param>
    /// <returns>The id</returns>
    public static string TrackIdOf(Track track) => IdOf(LibraryRef.Parse(track.Ref, LibraryKeys.Track));

    /// <summary>
    /// A music library as the settings keep it
    /// </summary>
    /// <param name="library">The library</param>
    /// <returns>The library</returns>
    public static MusicFolder FolderOf(PlexDirectory library) => new MusicFolder(library.Key, library.Title);

    #endregion

    #region Private methods

    /// <summary>
    /// The item the server has at a path
    /// </summary>
    /// <param name="path">The path</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The item</returns>
    /// <exception cref="ControlException">No such item: <see cref="ControlErrorKind.NotFound"/></exception>
    private async Task<PlexItem> ReadOneAsync(string path, CancellationToken cancellationToken) =>
        (await this._lists.ReadAsync(path, 0, 1, cancellationToken)).Items.FirstOrDefault()
        ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown item {path}");

    /// <summary>
    /// A page of the items of a kind; with a filter, of those with a word of the title that begins with it
    /// </summary>
    /// <param name="kind">The kind of the items</param>
    /// <param name="order">The order</param>
    /// <param name="filter">The text searched; <see langword="null"/> for all the items</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page</returns>
    private async Task<Page<PlexItem>> ReadAsync(
        int kind, string order, string? filter, int offset, int count, CancellationToken cancellationToken)
    {
        if (filter is not null && !IsSearched(filter))
            return new Page<PlexItem>(offset, 0, []);

        PlexList list = filter is null ? new PlexList(kind, order) : new PlexList(kind, order, TitleOf(filter));
        return await this._lists.ReadAsync(list, offset, count, cancellationToken);
    }

    /// <summary>
    /// A page of a list of albums
    /// </summary>
    /// <param name="list">The list</param>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page</returns>
    private async Task<Page<Album>> ReadAlbumsAsync(
        PlexList list, int offset, int count, CancellationToken cancellationToken) =>
        (await this._lists.ReadAsync(list, offset, count, cancellationToken)).Map(album => this.AlbumOf(album));

    /// <summary>
    /// An artist with a page of its albums, by year
    /// </summary>
    /// <param name="id">The id of the artist</param>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <param name="filters">What the albums must be besides</param>
    /// <returns>The artist</returns>
    private async Task<ArtistDetail> ReadArtistAsync(
        string id, int offset, int count, CancellationToken cancellationToken, params IReadOnlyList<Parameter> filters)
    {
        PlexItem artist = await this.GetItemAsync(id, cancellationToken);
        // An artist is of one library
        Page<PlexItem> albums = await this._lists.ReadAsync(
            "library/all",
            offset,
            count,
            cancellationToken,
            [
                new Parameter("type", $"{PlexList.Albums}"),
                new Parameter("sort", $"year,{ByName}"),
                new Parameter("artist.id", id),
                .. filters,
            ]);
        return new ArtistDetail(ArtistOf(artist), albums.Map(album => this.AlbumOf(album)));
    }

    /// <summary>
    /// The genres of the albums, which the libraries share
    /// </summary>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The genres, by name</returns>
    private async Task<IReadOnlyList<PlexDirectory>> ReadGenresAsync(CancellationToken cancellationToken) =>
    [
        .. (await this._lists.ReadGroupsAsync(
            "genre", cancellationToken, new Parameter("type", $"{PlexList.Albums}")))
            .DistinctBy(genre => genre.Key)
            .OrderBy(genre => genre.Title, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>
    /// Where each initial letter starts in the list of a kind, which only the names have
    /// </summary>
    /// <param name="kind">The kind of the items</param>
    /// <param name="sort">The order the letters are of</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The letters</returns>
    private async Task<IReadOnlyList<IndexLetter>> ReadLettersAsync(
        int kind, LibrarySort? sort, CancellationToken cancellationToken)
    {
        if (sort is not (null or LibrarySort.Name))
            return [];

        IEnumerable<PlexDirectory> letters = await this._lists.ReadGroupsAsync(
            "firstCharacter", cancellationToken, new Parameter("type", $"{kind}"), new Parameter("sort", "titleSort"));
        // Numbers and symbols come first, under #, and the other alphabets after Z
        return IndexLetter.FromCounts(letters
            .GroupBy(letter => s_sortedAs.GetValueOrDefault(letter.Title, letter.Title))
            .OrderBy(letter => letter.Key, StringComparer.Ordinal)
            .Select(letter => new KeyValuePair<string, int>(letter.Key, letter.Sum(part => part.Size))));
    }

    /// <summary>
    /// The tracks of an album, in its order
    /// </summary>
    /// <param name="id">The id of the album</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The tracks</returns>
    private Task<IReadOnlyList<PlexItem>> ReadAlbumAsync(string id, CancellationToken cancellationToken) =>
        this._lists.ReadAllAsync($"library/metadata/{id}/children", cancellationToken);

    /// <summary>
    /// Tracks with their streams
    /// </summary>
    /// <param name="tracks">The tracks</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The tracks</returns>
    private async Task<PlexItem[]> ReadStreamsAsync(
        IReadOnlyList<PlexItem> tracks, CancellationToken cancellationToken)
    {
        string ids = string.Join(',', tracks.Select(track => track.RatingKey));
        return [.. (await this._lists.ReadAsync($"library/metadata/{ids}", 0, MaxIds, cancellationToken)).Items];
    }

    /// <summary>
    /// The format of an album, the one of its first track
    /// </summary>
    /// <param name="tracks">The tracks of the album</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The format</returns>
    private async Task<TrackFormat> ReadFormatAsync(
        IReadOnlyList<PlexItem> tracks, CancellationToken cancellationToken) =>
        FormatOf(tracks.Count > 0
            ? (await this.ReadStreamsAsync([tracks[0]], cancellationToken)).FirstOrDefault()
            : null);

    /// <summary>
    /// The items of the kind of another one that sound like it, the nearest first
    /// </summary>
    /// <param name="id">The id of the item, an album or a track</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The items; none from a server that does not find them</returns>
    private Task<IReadOnlyList<PlexItem>> ReadNearestAsync(
        string id, int count, CancellationToken cancellationToken) =>
        this.ReadOfferedAsync(
            client => client.ReadAsync(
                $"library/metadata/{id}/nearest", cancellationToken, new Parameter("limit", $"{count}")),
            cancellationToken);

    /// <summary>
    /// Reads what the server offers only with Plex Pass
    /// </summary>
    /// <param name="ask">The request</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The items; none from a server without it, which refuses the request or does not know it</returns>
    private async Task<IReadOnlyList<PlexItem>> ReadOfferedAsync(
        Func<PlexClient, Task<PlexContainer>> ask, CancellationToken cancellationToken)
    {
        try
        {
            return (await this._calls.CallAsync(_ => ask(this._client), cancellationToken)).Metadata ?? [];
        }
        catch (ControlException error)
        {
            if (error.Kind != ControlErrorKind.NotFound
                && error.InnerException is not HttpRequestException { StatusCode: HttpStatusCode.Forbidden })
                throw;

            return [];
        }
    }

    /// <summary>
    /// Adds tracks at the end of a playlist
    /// </summary>
    /// <param name="id">The id of the playlist</param>
    /// <param name="tracks">The ids of the tracks</param>
    /// <param name="cancellationToken">Stops the requests</param>
    private async Task AddAsync(string id, IEnumerable<string> tracks, CancellationToken cancellationToken)
    {
        foreach (string[] added in tracks.Chunk(MaxIds))
            await this._calls.SendAsync(
                this._client, HttpMethod.Put, EntriesOf(id), cancellationToken, this.UriOf(added));
    }

    /// <summary>
    /// The id of a track in a playlist
    /// </summary>
    /// <param name="id">The id of the playlist</param>
    /// <param name="index">The index of the track</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The id</returns>
    /// <exception cref="ControlException">No such track: <see cref="ControlErrorKind.NotFound"/></exception>
    private async Task<long> EntryAtAsync(string id, int index, CancellationToken cancellationToken) =>
        (await this._lists.ReadAsync(EntriesOf(id), index, 1, cancellationToken)).Items.FirstOrDefault()?.PlaylistItemId
        ?? throw LibraryLists.NoTrack(index);

    /// <summary>
    /// The parameter that names tracks to put in a playlist
    /// </summary>
    /// <param name="tracks">The ids of the tracks</param>
    /// <returns>The parameter</returns>
    private Parameter UriOf(IEnumerable<string> tracks) =>
        new Parameter("uri", $"{this._items}{string.Join(',', tracks)}");

    /// <summary>
    /// The path of the tracks of a playlist
    /// </summary>
    /// <param name="id">The id of the playlist</param>
    /// <returns>The path</returns>
    private static string EntriesOf(string id) => $"playlists/{id}/items";

    /// <summary>
    /// The items of a kind with the heart, by name
    /// </summary>
    /// <param name="kind">The kind</param>
    /// <returns>The list</returns>
    private static PlexList FavoritesOf(int kind) =>
        new PlexList(kind, ByName, new Parameter("userRating", $"{FavoriteRating}"));

    /// <summary>
    /// Whether a text has something to search: the server finds everything for one without a letter or a digit
    /// </summary>
    /// <param name="text">The text</param>
    /// <returns>Whether it has</returns>
    private static bool IsSearched(string text) => text.Any(char.IsLetterOrDigit);

    /// <summary>
    /// The filter of the items with a text in the title. The server takes a comma for one text or the other.
    /// </summary>
    /// <param name="text">The text</param>
    /// <returns>The filter</returns>
    private static Parameter TitleOf(string text) => new Parameter("title", text.Replace(',', ' '));

    /// <summary>
    /// The id of an item, which goes in the path of a request
    /// </summary>
    /// <param name="item">The reference of the item</param>
    /// <returns>The id</returns>
    /// <exception cref="ControlException">It is not an id: <see cref="ControlErrorKind.NotFound"/></exception>
    private static string IdOf(LibraryRef item) => item.IdWhen(id => id.All(char.IsAsciiDigit));

    /// <summary>
    /// The key of an image, whose path changes with it
    /// </summary>
    /// <param name="path">The path</param>
    /// <returns>The key; <see langword="null"/> without an image</returns>
    private static string? ImageKeyOf(string? path) => string.IsNullOrEmpty(path) ? null : TextKey.Of(path);

    /// <summary>
    /// An artist as the clients show it
    /// </summary>
    /// <param name="artist">The artist</param>
    /// <returns>The artist</returns>
    private static Artist ArtistOf(PlexItem artist) => new Artist(
        new LibraryRef(LibraryKeys.Artist, artist.RatingKey).Term, artist.Title ?? "", ImageKeyOf(artist.Thumb), false);

    /// <summary>
    /// An album as the clients show it
    /// </summary>
    /// <param name="album">The album</param>
    /// <param name="format">Its format; <see langword="null"/> for the one read before, if any</param>
    /// <returns>The album</returns>
    private Album AlbumOf(PlexItem album, TrackFormat? format = null) => this._formats.WithFormat(
        new Album(
            new LibraryRef(LibraryKeys.Album, album.RatingKey).Term,
            album.Title ?? "",
            album.ParentTitle,
            album.Year,
            ImageKeyOf(album.Thumb ?? album.ParentThumb),
            false,
            ArtistRef: LibraryRef.TermOf(LibraryKeys.Artist, album.ParentRatingKey)),
        album.RatingKey,
        format);

    /// <summary>
    /// A genre as the clients show it
    /// </summary>
    /// <param name="genre">The genre</param>
    /// <returns>The genre</returns>
    private static Genre GenreOf(PlexDirectory genre) =>
        new Genre(new LibraryRef(LibraryKeys.Genre, genre.Key).Term, genre.Title, false);

    /// <summary>
    /// A playlist as the clients show it
    /// </summary>
    /// <param name="playlist">The playlist</param>
    /// <returns>The playlist</returns>
    private static Playlist PlaylistOf(PlexItem playlist) => new Playlist(
        new LibraryRef(LibraryKeys.Playlist, playlist.RatingKey).Term,
        playlist.Title ?? "",
        playlist.LeafCount,
        ImageKeyOf(playlist.Composite),
        !playlist.Smart,
        false);

    /// <summary>
    /// The format of a track
    /// </summary>
    /// <param name="track">The track with its streams, if any</param>
    /// <returns>The format</returns>
    private static TrackFormat FormatOf(PlexItem? track)
    {
        PlexStream? stream = track?.File?.Stream?.FirstOrDefault(stream => stream.StreamType == PlexStream.Audio);
        return TrackFormat.FromFfmpeg(stream?.Codec, track?.File?.Path, stream?.SamplingRate, stream?.BitDepth);
    }

    /// <summary>
    /// The duration of a track
    /// </summary>
    /// <param name="track">The track</param>
    /// <returns>The seconds; <see langword="null"/> when the server does not know them</returns>
    private static double? SecondsOf(PlexItem track) => track.Duration / 1000.0;

    #endregion
}
