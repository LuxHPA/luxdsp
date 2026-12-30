// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Sources.Jellyfin;

/// <summary>
/// The library of a Jellyfin server. The lists come in pages with their totals, sorted by the server, and hold the
/// music libraries of the settings; a playlist keeps the tracks it has. The albums have no format: each takes the one
/// of its first track.
/// </summary>
internal sealed class JellyfinLibrary : IServerLibrary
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

    /// <summary>
    /// The albums on the server
    /// </summary>
    private const string Albums = "MusicAlbum";

    /// <summary>
    /// The tracks on the server
    /// </summary>
    private const string Tracks = "Audio";

    /// <summary>
    /// The last plays the albums played recently are taken from
    /// </summary>
    private const int RecentPlays = 500;

    /// <summary>
    /// The most albums similar to another one
    /// </summary>
    private const int MaxSimilar = 50;

    /// <summary>
    /// The most tracks of a radio, as many as the server gives by itself
    /// </summary>
    private const int MaxRadio = 200;

    /// <summary>
    /// The tracks added to a playlist in a request, whose ids go in its address
    /// </summary>
    private const int MaxAdded = 100;

    #endregion

    #region Static fields

    /// <summary>
    /// The artists of the albums
    /// </summary>
    private static readonly JellyfinList s_artists = new JellyfinList(
        "Artists/AlbumArtists", JellyfinOrder.Name, true);

    /// <summary>
    /// The genres of the music
    /// </summary>
    private static readonly JellyfinList s_genres = new JellyfinList("MusicGenres", JellyfinOrder.Name, true);

    /// <summary>
    /// The playlists of music the user sees
    /// </summary>
    private static readonly JellyfinList s_playlists = new JellyfinList(
        "Items", JellyfinOrder.Name, false, [.. JellyfinList.Of("Playlist"), new Parameter("mediaTypes", "Audio")])
    {
        Extra = "ChildCount",
    };

    #endregion

    #region Fields

    /// <summary>
    /// The interface of the server
    /// </summary>
    private readonly JellyfinClient _client;

    /// <summary>
    /// Runs the requests with their failures as <see cref="ControlException"/>
    /// </summary>
    private readonly ServerCalls _calls;

    /// <summary>
    /// The id of the user
    /// </summary>
    private readonly string _userId;

    /// <summary>
    /// What was read and holds until the library changes
    /// </summary>
    private readonly LibraryMemory _memory = new LibraryMemory();

    /// <summary>
    /// The lists of the server
    /// </summary>
    private readonly JellyfinLists _lists;

    /// <summary>
    /// The formats of the albums read
    /// </summary>
    private readonly AlbumFormatCache _formats;

    #endregion

    #region Constructor

    /// <summary>
    /// Reads the library through <paramref name="client"/>
    /// </summary>
    /// <param name="client">The interface of the server</param>
    /// <param name="calls">Runs the requests</param>
    /// <param name="settings">The settings, with the user and the music libraries to show</param>
    public JellyfinLibrary(JellyfinClient client, ServerCalls calls, JellyfinSourceSettings settings)
    {
        this._client = client;
        this._calls = calls;
        this._userId = settings.Login.UserId;
        this._lists = new JellyfinLists(
            client, calls, [.. settings.MusicFolders.Select(folder => folder.Id)], this._memory);
        this._formats = new AlbumFormatCache(async (id, token) =>
            FormatOf((await this.ReadAlbumAsync(id, token)).FirstOrDefault()));
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Forgets what was read, as the library changed
    /// </summary>
    public void Forget()
    {
        this._memory.Forget();
        this._formats.Clear();
    }

    /// <inheritdoc/>
    public async Task<Page<Artist>> GetArtistsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        (await this.ReadAsync(
            s_artists with { Order = NameOrAdded(sort) }, filter, offset, count, cancellationToken)).Map(ArtistOf);

    /// <inheritdoc/>
    public async Task<Page<Album>> GetAlbumsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        JellyfinOrder order = sort switch
        {
            null or LibrarySort.Name => JellyfinOrder.Album,
            LibrarySort.Artist => JellyfinOrder.AlbumArtist,
            LibrarySort.Year => JellyfinOrder.AlbumYear,
            LibrarySort.Added => JellyfinOrder.AlbumAdded,
            _ => throw NotSorted(sort),
        };
        return (await this.ReadAsync(JellyfinList.Items(Albums, order), filter, offset, count, cancellationToken))
            .Map(album => this.AlbumOf(album));
    }

    /// <inheritdoc/>
    public async Task<Page<Track>> GetTracksAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        JellyfinOrder order = sort switch
        {
            null or LibrarySort.Name => JellyfinOrder.Track,
            LibrarySort.Artist => JellyfinOrder.TrackArtist,
            LibrarySort.Year => JellyfinOrder.TrackYear,
            LibrarySort.Album => JellyfinOrder.TrackAlbum,
            LibrarySort.Added => JellyfinOrder.TrackAdded,
            LibrarySort.MostPlayed => JellyfinOrder.MostPlayed,
            _ => throw NotSorted(sort),
        };
        return (await this.ReadAsync(JellyfinList.Items(Tracks, order), filter, offset, count, cancellationToken))
            .Map(track => TrackOf(track));
    }

    /// <inheritdoc/>
    public async Task<Page<Genre>> GetGenresAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        (await this.ReadAsync(s_genres, filter, offset, count, cancellationToken)).Map(GenreOf);

    /// <inheritdoc/>
    public async Task<Page<Playlist>> GetPlaylistsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        Page<JellyfinItem> page = await this.ReadAsync(
            s_playlists with { Order = NameOrAdded(sort) }, filter, offset, count, cancellationToken);
        IReadOnlyList<bool> editable = await LibraryLists.EachAsync(
            page.Items, (playlist, token) => this.IsEditableAsync(playlist.Id, token), cancellationToken);
        return new Page<Playlist>(
            offset, page.Total, [.. page.Items.Select((playlist, index) => PlaylistOf(playlist, editable[index]))]);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetArtistIndexAsync(
        LibrarySort? sort, CancellationToken cancellationToken) =>
        this.LettersAsync(s_artists, sort, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetAlbumIndexAsync(
        LibrarySort? sort, CancellationToken cancellationToken) =>
        this.LettersAsync(JellyfinList.Items(Albums, JellyfinOrder.Album), sort, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetGenreIndexAsync(
        LibrarySort? sort, CancellationToken cancellationToken) =>
        this.LettersAsync(s_genres, sort, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> GetNewMusicAsync(int offset, int count, CancellationToken cancellationToken) =>
        this.GetAlbumsAsync(offset, count, LibrarySort.Added, null, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>
    /// The server knows when a track was played, not an album: the albums are those of the last
    /// <see cref="RecentPlays"/> tracks played
    /// </remarks>
    public async Task<Page<Album>> GetRecentlyPlayedAsync(int offset, int count, CancellationToken cancellationToken)
    {
        Page<JellyfinItem> played = await this._lists.ReadAsync(
            JellyfinList.Items(Tracks, JellyfinOrder.Played, new Parameter("isPlayed", "true")),
            0,
            RecentPlays,
            cancellationToken);
        string[] albums = [.. played.Items.Select(track => track.AlbumId).OfType<string>().Distinct()];
        return (await this._lists.ReadAsync(albums, offset, count, cancellationToken))
            .Map(album => this.AlbumOf(album));
    }

    /// <inheritdoc/>
    public async Task<Page<Album>> GetFavoriteAlbumsAsync(int offset, int count, CancellationToken cancellationToken) =>
        (await this._lists.ReadAsync(
            FavoritesOf(JellyfinList.Items(Albums, JellyfinOrder.Album)), offset, count, cancellationToken))
        .Map(album => this.AlbumOf(album));

    /// <inheritdoc/>
    public async Task<Page<Artist>> GetFavoriteArtistsAsync(
        int offset, int count, CancellationToken cancellationToken) =>
        (await this._lists.ReadAsync(FavoritesOf(s_artists), offset, count, cancellationToken)).Map(ArtistOf);

    /// <inheritdoc/>
    public async Task<Page<Track>> GetFavoriteTracksAsync(int offset, int count, CancellationToken cancellationToken) =>
        (await this._lists.ReadAsync(
            FavoritesOf(JellyfinList.Items(Tracks, JellyfinOrder.Track)), offset, count, cancellationToken))
        .Map(track => TrackOf(track));

    /// <inheritdoc/>
    public Task<CatalogDetail> GetRadioAsync(int offset, int count, CancellationToken cancellationToken) =>
        Task.FromResult(new CatalogDetail(new Page<CatalogItem>(offset, 0, [])));

    /// <inheritdoc/>
    public async Task<ArtistDetail> GetArtistAsync(
        string artistRef, int offset, int count, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(artistRef, Artist));
        JellyfinItem artist = await this.GetItemAsync(id, cancellationToken);
        Page<JellyfinItem> albums = await this._lists.ReadAsync(AlbumsOf(id), offset, count, cancellationToken);
        return new ArtistDetail(ArtistOf(artist), albums.Map(album => this.AlbumOf(album)));
    }

    /// <inheritdoc/>
    public async Task<ArtistDetail> GetArtistAlbumsAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(albumRef, Album));
        JellyfinItem album = await this.GetItemAsync(id, cancellationToken);
        string artistId = album.AlbumArtists?.FirstOrDefault()?.Id
            ?? throw new ControlException(ControlErrorKind.NotFound, $"album {albumRef} has no artist");
        JellyfinItem artist = await this.GetItemAsync(artistId, cancellationToken);
        Page<JellyfinItem> others = await this._lists.ReadAsync(
            AlbumsOf(artistId).With("excludeItemIds", id), offset, count, cancellationToken);
        return new ArtistDetail(ArtistOf(artist), others.Map(other => this.AlbumOf(other)));
    }

    /// <inheritdoc/>
    public async Task<AlbumDetail> GetAlbumAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(albumRef, Album));
        JellyfinItem album = await this.GetItemAsync(id, cancellationToken);
        IReadOnlyList<JellyfinItem> tracks = await this.ReadAlbumAsync(id, cancellationToken);
        bool discs = DiscsOf(tracks) > 1;
        return new AlbumDetail(
            this.AlbumOf(album, FormatOf(tracks.FirstOrDefault())),
            Page<JellyfinItem>.Of(tracks, offset, count).Map(track => TrackOf(track, discs)));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The server picks them at random among the albums of the same genres: a choice holds until the library changes,
    /// so that its pages are of one list. An album without a genre has none: the server would pick any album.
    /// </remarks>
    public async Task<Page<Album>> GetSimilarAlbumsAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(albumRef, Album));
        IReadOnlyList<string> similar = await this._memory.GetAsync<IReadOnlyList<string>>($"similar:{id}", async () =>
        {
            JellyfinItem album = await this.GetItemAsync(id, cancellationToken);
            if (album.GenreItems is not { Count: > 0 })
                return [];

            // The page of the album already has the others of its artists
            IReadOnlyList<JellyfinItem> albums = await this._lists.AlikeAsync(
                album,
                $"Items/{id}/Similar",
                Albums,
                MaxSimilar,
                cancellationToken,
                new Parameter(
                    "excludeArtistIds", string.Join(',', (album.AlbumArtists ?? []).Select(artist => artist.Id))));
            return [.. albums.Select(other => other.Id)];
        });
        return (await this._lists.ReadAsync(similar, offset, count, cancellationToken))
            .Map(album => this.AlbumOf(album));
    }

    /// <inheritdoc/>
    public async Task<AlbumInfo> GetAlbumInfoAsync(string albumRef, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(albumRef, Album));
        JellyfinItem album = await this.GetItemAsync(id, cancellationToken);
        IReadOnlyList<JellyfinItem> tracks = await this.ReadAlbumAsync(id, cancellationToken);
        return AlbumInfo.FromTracks(
            album.ProductionYear,
            DiscsOf(tracks),
            [.. tracks.Select(track => new TrackInfo(
                FormatOf(track), SecondsOf(track), track.DateCreated, track.Path))]);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<AlbumFormat>> GetAlbumFormatsAsync(
        IReadOnlyList<string> albumRefs, CancellationToken cancellationToken) =>
        this._formats.GetAsync(
            [.. albumRefs.Select(albumRef => new LibraryRef(Album, IdOf(LibraryRef.Parse(albumRef, Album))))],
            cancellationToken);

    /// <inheritdoc/>
    public async Task<GenreDetail> GetGenreAsync(
        string genreRef, int offset, int count, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(genreRef, Genre));
        JellyfinItem genre = await this.GetItemAsync(id, cancellationToken);
        Page<JellyfinItem> albums = await this._lists.ReadAsync(
            JellyfinList.Items(Albums, JellyfinOrder.Album, new Parameter("genreIds", id)),
            offset,
            count,
            cancellationToken);
        return new GenreDetail(GenreOf(genre), albums.Map(album => this.AlbumOf(album)));
    }

    /// <inheritdoc/>
    public async Task<PlaylistDetail> GetPlaylistAsync(
        string playlistRef, int offset, int count, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(playlistRef, Playlist));
        JellyfinItem playlist = await this.GetItemAsync(id, cancellationToken);
        bool editable = await this.IsEditableAsync(id, cancellationToken);
        Page<JellyfinItem> tracks = await this._lists.ReadAsync(EntriesOf(id), offset, count, cancellationToken);
        return new PlaylistDetail(PlaylistOf(playlist, editable), tracks.Map(track => TrackOf(track)));
    }

    /// <inheritdoc/>
    public async Task<Playlist> CreatePlaylistAsync(
        string name, IReadOnlyList<Track> tracks, CancellationToken cancellationToken)
    {
        await this.CheckFreeAsync(name, cancellationToken);
        JellyfinNewPlaylist body = new JellyfinNewPlaylist(name, [.. tracks.Select(TrackIdOf)], Tracks, false);
        JellyfinItem created = await this._calls.CallAsync(
            token => this._client.PostAsync(
                "Playlists",
                body,
                JellyfinJsonContext.Default.JellyfinNewPlaylist,
                JellyfinJsonContext.Default.JellyfinItem,
                token),
            cancellationToken);
        return PlaylistOf(created with { Name = name, ChildCount = tracks.Count }, true);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The server knows the tracks of a playlist by their id: of a track that is there more than once it moves the
    /// first and removes them all
    /// </remarks>
    public async Task EditPlaylistAsync(PlaylistEdit edit, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(edit.PlaylistRef, Playlist));
        switch (edit)
        {
            case PlaylistEdit.Rename rename:
                await this.CheckFreeAsync(rename.Name, cancellationToken);
                await this._calls.CallAsync(
                    token => this._client.PostAsync(
                        $"Playlists/{id}",
                        new JellyfinPlaylistName(rename.Name),
                        JellyfinJsonContext.Default.JellyfinPlaylistName,
                        token),
                    cancellationToken);
                break;
            case PlaylistEdit.Delete:
                await this.SendAsync(HttpMethod.Delete, $"Items/{id}", cancellationToken);
                break;
            case PlaylistEdit.MoveTrack move:
                string moved = await this.EntryAtAsync(id, move.From, cancellationToken);
                await this.SendAsync(
                    HttpMethod.Post, $"Playlists/{id}/Items/{moved}/Move/{move.To}", cancellationToken);
                break;
            case PlaylistEdit.RemoveTrack remove:
                string removed = await this.EntryAtAsync(id, remove.Index, cancellationToken);
                await this.SendAsync(
                    HttpMethod.Delete,
                    $"Playlists/{id}/Items",
                    cancellationToken,
                    new Parameter("entryIds", removed));
                break;
            case PlaylistEdit.AddTracks add:
                IReadOnlyList<JellyfinItem> tracks = await this.GetTracksAsync(
                    LibraryRef.Parse(add.Ref, Track, Album, Artist, Playlist), cancellationToken);
                foreach (JellyfinItem[] added in tracks.Chunk(MaxAdded))
                    await this.SendAsync(
                        HttpMethod.Post,
                        $"Playlists/{id}/Items",
                        cancellationToken,
                        new Parameter("ids", string.Join(',', added.Select(track => track.Id))));
                break;
            default:
                throw new ControlException(
                    ControlErrorKind.NotSupported, $"the server does not take {edit.GetType().Name}");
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
    public async Task<IReadOnlyList<JellyfinItem>> GetTracksAsync(LibraryRef item, CancellationToken cancellationToken)
    {
        string id = IdOf(item);
        IReadOnlyList<JellyfinItem> tracks = item.Key switch
        {
            Track => [await this.GetItemAsync(id, cancellationToken)],
            Album => await this.ReadAlbumAsync(id, cancellationToken),
            Artist => await this._lists.ReadAllAsync(
                JellyfinList.Items(Tracks, JellyfinOrder.TrackAlbumYear, new Parameter("albumArtistIds", id)),
                cancellationToken),
            Genre => await this._lists.ReadAllAsync(
                JellyfinList.Items(Tracks, JellyfinOrder.TrackAlbum, new Parameter("genreIds", id)), cancellationToken),
            _ => await this._lists.ReadAllAsync(EntriesOf(id), cancellationToken),
        };
        return tracks.Count > 0 ? tracks : throw new ControlException(
            ControlErrorKind.NotFound, $"{item.Term} has no tracks");
    }

    /// <summary>
    /// The radio the server makes from a track: the track, and then others of its genres at random
    /// </summary>
    /// <param name="trackRef">The reference of the track</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The tracks</returns>
    public async Task<IReadOnlyList<JellyfinItem>> GetMixAsync(string trackRef, CancellationToken cancellationToken)
    {
        string id = IdOf(LibraryRef.Parse(trackRef, Track));
        JellyfinItem track = await this.GetItemAsync(id, cancellationToken);
        IReadOnlyList<JellyfinItem> mix = await this._lists.AlikeAsync(
            track, $"Items/{id}/InstantMix", Tracks, MaxRadio, cancellationToken);
        return [track, .. mix.Where(other => other.Id != id)];
    }

    /// <summary>
    /// Sends a request without a body, its failures as <see cref="ControlException"/>
    /// </summary>
    /// <param name="method">The HTTP method</param>
    /// <param name="path">The path</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <param name="parameters">The parameters of the address</param>
    public Task SendAsync(
        HttpMethod method,
        string path,
        CancellationToken cancellationToken,
        params IEnumerable<Parameter> parameters) =>
        this._calls.CallAsync(token => this._client.SendAsync(method, path, token, parameters), cancellationToken);

    /// <summary>
    /// A track as the clients show it
    /// </summary>
    /// <param name="track">The track</param>
    /// <param name="discs">Whether its album has more discs</param>
    /// <returns>The track</returns>
    public static Track TrackOf(JellyfinItem track, bool discs = false)
    {
        // The page of an artist that has only tracks on the albums of others would be empty
        JellyfinName? artist = track.ArtistItems?.FirstOrDefault();
        bool hasPage = track.AlbumArtists?.Any(other => other.Id == artist?.Id) == true;
        return new Track(
            new LibraryRef(Track, track.Id).Term,
            track.Name ?? "",
            artist is null ? null : string.Join(", ", track.ArtistItems!.Select(other => other.Name)),
            track.Album,
            SecondsOf(track),
            track.IndexNumber,
            discs ? track.ParentIndexNumber : null,
            ImageKeyOf(track) ?? ImageKeyOf(track.AlbumId, track.AlbumPrimaryImageTag),
            true,
            LibraryRef.TermOf(Album, track.AlbumId),
            hasPage ? LibraryRef.TermOf(Artist, artist?.Id) : null);
    }

    /// <summary>
    /// The id of a track of a queue on the server
    /// </summary>
    /// <param name="track">The track</param>
    /// <returns>The id</returns>
    public static string TrackIdOf(Track track) => LibraryRef.Parse(track.Ref, Track).Id;

    /// <summary>
    /// The id of an item, which goes in the path of a request
    /// </summary>
    /// <param name="item">The reference of the item</param>
    /// <returns>The id</returns>
    /// <exception cref="ControlException">It is not an id: <see cref="ControlErrorKind.NotFound"/></exception>
    public static string IdOf(LibraryRef item) => Guid.TryParseExact(item.Id, "N", out _)
        ? item.Id
        : throw new ControlException(ControlErrorKind.NotFound, $"unknown item {item.Term}");

    #endregion

    #region Private methods

    /// <summary>
    /// A page of a list; with a filter, of what a search finds in it
    /// </summary>
    /// <param name="list">The list</param>
    /// <param name="filter">The text searched; <see langword="null"/> for all the items</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The page</returns>
    private Task<Page<JellyfinItem>> ReadAsync(
        JellyfinList list, string? filter, int offset, int count, CancellationToken cancellationToken) =>
        filter is null
            ? this._lists.ReadAsync(list, offset, count, cancellationToken)
            : this._lists.FindAsync(list, filter, offset, count, cancellationToken);

    /// <summary>
    /// The letters of a list, which only the names have
    /// </summary>
    /// <param name="list">The list, by name</param>
    /// <param name="sort">The order the letters are of</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The letters</returns>
    private async Task<IReadOnlyList<IndexLetter>> LettersAsync(
        JellyfinList list, LibrarySort? sort, CancellationToken cancellationToken) =>
        sort is null or LibrarySort.Name ? await this._lists.LettersAsync(list, cancellationToken) : [];

    /// <summary>
    /// An item
    /// </summary>
    /// <param name="id">The id</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The item</returns>
    /// <exception cref="ControlException">No such item: <see cref="ControlErrorKind.NotFound"/></exception>
    private Task<JellyfinItem> GetItemAsync(string id, CancellationToken cancellationToken) =>
        this._calls.CallAsync(
            token => this._client.GetAsync($"Items/{id}", JellyfinJsonContext.Default.JellyfinItem, token),
            cancellationToken);

    /// <summary>
    /// The tracks of an album, with their streams. The server gives those in the folders of the discs with the album: a
    /// recursive list would have it search the whole library.
    /// </summary>
    /// <param name="id">The id of the album</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The tracks, in the order of the album</returns>
    private Task<IReadOnlyList<JellyfinItem>> ReadAlbumAsync(string id, CancellationToken cancellationToken) =>
        this._lists.ReadAllAsync(
            new JellyfinList(
                "Items",
                JellyfinOrder.Disc,
                false,
                new Parameter("parentId", id),
                new Parameter("includeItemTypes", Tracks))
            {
                Extra = "MediaStreams",
            },
            cancellationToken);

    /// <summary>
    /// The id of a track of a playlist
    /// </summary>
    /// <param name="id">The id of the playlist</param>
    /// <param name="index">The index of the track</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The id</returns>
    /// <exception cref="ControlException">No such track: <see cref="ControlErrorKind.NotFound"/></exception>
    private async Task<string> EntryAtAsync(string id, int index, CancellationToken cancellationToken) =>
        (await this._lists.ReadAsync(EntriesOf(id), index, 1, cancellationToken)).Items.FirstOrDefault()?.Id
        ?? throw new ControlException(ControlErrorKind.NotFound, $"the playlist has no track {index}");

    /// <summary>
    /// Whether the user can change a playlist: its own ones, and those of others shared to be changed
    /// </summary>
    /// <param name="id">The id of the playlist</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>Whether the user can change it</returns>
    private async Task<bool> IsEditableAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            return (await this._calls.CallAsync(
                token => this._client.GetAsync(
                    $"Playlists/{id}/Users/{this._userId}", JellyfinJsonContext.Default.JellyfinPermission, token),
                cancellationToken)).CanEdit;
        }
        catch (ControlException error)
        {
            // The server has no permission of the user for a playlist of others that is only public
            if (error.Kind != ControlErrorKind.NotFound)
                throw;

            return false;
        }
    }

    /// <summary>
    /// Refuses the name of another playlist, which the server would take
    /// </summary>
    /// <param name="name">The name</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <exception cref="ControlException">The name is taken: <see cref="ControlErrorKind.Failed"/></exception>
    private async Task CheckFreeAsync(string name, CancellationToken cancellationToken)
    {
        if ((await this._lists.ReadAllAsync(s_playlists, cancellationToken)).Any(playlist => playlist.Name == name))
            throw new ControlException(ControlErrorKind.Failed, $"a playlist named {name} exists");
    }

    /// <summary>
    /// The order of a list of names, which takes the name and the date
    /// </summary>
    /// <param name="sort">The order asked for</param>
    /// <returns>The order</returns>
    private static JellyfinOrder NameOrAdded(LibrarySort? sort) => sort switch
    {
        null or LibrarySort.Name => JellyfinOrder.Name,
        LibrarySort.Added => JellyfinOrder.NameAdded,
        _ => throw NotSorted(sort),
    };

    /// <summary>
    /// The failure of an order the server does not sort a list by
    /// </summary>
    /// <param name="sort">The order</param>
    /// <returns>The failure</returns>
    private static ControlException NotSorted(LibrarySort? sort) =>
        new ControlException(ControlErrorKind.NotSupported, $"the server does not sort the list by {sort}");

    /// <summary>
    /// The favorites of a list
    /// </summary>
    /// <param name="list">The list</param>
    /// <returns>The favorites</returns>
    private static JellyfinList FavoritesOf(JellyfinList list) => list.With("isFavorite", "true");

    /// <summary>
    /// The albums of an artist, by year
    /// </summary>
    /// <param name="id">The id of the artist</param>
    /// <returns>The albums</returns>
    private static JellyfinList AlbumsOf(string id) =>
        JellyfinList.Items(Albums, JellyfinOrder.AlbumYear, new Parameter("albumArtistIds", id));

    /// <summary>
    /// The tracks of a playlist, in its order
    /// </summary>
    /// <param name="id">The id of the playlist</param>
    /// <returns>The tracks</returns>
    private static JellyfinList EntriesOf(string id) => new JellyfinList($"Playlists/{id}/Items", null, false);

    /// <summary>
    /// The key of the image of an item
    /// </summary>
    /// <param name="item">The item</param>
    /// <returns>The key; <see langword="null"/> without an image</returns>
    private static string? ImageKeyOf(JellyfinItem item) =>
        ImageKeyOf(item.Id, item.ImageTags?.GetValueOrDefault("Primary"));

    /// <summary>
    /// The key of an image, another one when the image changes
    /// </summary>
    /// <param name="id">The id of the item the image is of</param>
    /// <param name="tag">The version of the image</param>
    /// <returns>The key; <see langword="null"/> without an image</returns>
    private static string? ImageKeyOf(string? id, string? tag) =>
        id is null || string.IsNullOrEmpty(tag) ? null : TextKey.Of($"{id}/{tag}");

    /// <summary>
    /// An artist as the clients show it
    /// </summary>
    /// <param name="artist">The artist</param>
    /// <returns>The artist</returns>
    private static Artist ArtistOf(JellyfinItem artist) =>
        new Artist(new LibraryRef(Artist, artist.Id).Term, artist.Name ?? "", ImageKeyOf(artist), false);

    /// <summary>
    /// An album as the clients show it
    /// </summary>
    /// <param name="album">The album</param>
    /// <param name="format">Its format; <see langword="null"/> for the one read before, if any</param>
    /// <returns>The album</returns>
    private Album AlbumOf(JellyfinItem album, TrackFormat? format = null)
    {
        format ??= this._formats.Known(album.Id);
        JellyfinName? artist = album.AlbumArtists?.FirstOrDefault();
        return new Album(
            new LibraryRef(Album, album.Id).Term,
            album.Name ?? "",
            artist is null ? null : string.Join(", ", album.AlbumArtists!.Select(other => other.Name)),
            album.ProductionYear,
            ImageKeyOf(album),
            false,
            ArtistRef: LibraryRef.TermOf(Artist, artist?.Id),
            Codec: format?.Codec,
            SampleRate: format?.SampleRate,
            BitDepth: format?.BitDepth);
    }

    /// <summary>
    /// A genre as the clients show it
    /// </summary>
    /// <param name="genre">The genre</param>
    /// <returns>The genre</returns>
    private static Genre GenreOf(JellyfinItem genre) =>
        new Genre(new LibraryRef(Genre, genre.Id).Term, genre.Name ?? "", false);

    /// <summary>
    /// A playlist as the clients show it
    /// </summary>
    /// <param name="playlist">The playlist</param>
    /// <param name="editable">Whether the user can change it</param>
    /// <returns>The playlist</returns>
    private static Playlist PlaylistOf(JellyfinItem playlist, bool editable) => new Playlist(
        new LibraryRef(Playlist, playlist.Id).Term,
        playlist.Name ?? "",
        playlist.ChildCount,
        ImageKeyOf(playlist),
        editable,
        false);

    /// <summary>
    /// The format of a track. FFmpeg names PCM and DSD by how the samples are written: the name is the one of the file.
    /// It counts DSD in bytes of 8 samples of 1 bit.
    /// </summary>
    /// <param name="track">The track with its streams, if any</param>
    /// <returns>The format</returns>
    private static TrackFormat FormatOf(JellyfinItem? track)
    {
        JellyfinStream? stream = track?.MediaStreams?.FirstOrDefault(stream => stream.Type == "Audio");
        string? codec = stream?.Codec?.ToUpperInvariant();
        bool dsd = codec?.StartsWith("DSD_", StringComparison.Ordinal) == true;
        if (dsd || codec?.StartsWith("PCM_", StringComparison.Ordinal) == true)
            codec = Path.GetExtension(track!.Path)?.TrimStart('.').ToUpperInvariant();
        else if (codec?.StartsWith("WMA", StringComparison.Ordinal) == true)
            codec = "WMA";
        return dsd
            ? new TrackFormat(codec, stream!.SampleRate * 8, 1)
            : new TrackFormat(codec, stream?.SampleRate, stream?.BitDepth);
    }

    /// <summary>
    /// The number of discs of an album
    /// </summary>
    /// <param name="tracks">The tracks of the album</param>
    /// <returns>The number; <see langword="null"/> when the tracks do not tell their disc</returns>
    private static int? DiscsOf(IReadOnlyList<JellyfinItem> tracks) =>
        tracks.Select(track => track.ParentIndexNumber).OfType<int>().Distinct().Count() is int discs and > 0
            ? discs
            : null;

    /// <summary>
    /// The duration of a track
    /// </summary>
    /// <param name="track">The track</param>
    /// <returns>The seconds; <see langword="null"/> when the server does not know them</returns>
    private static double? SecondsOf(JellyfinItem track) =>
        track.RunTimeTicks > 0 ? TimeSpan.FromTicks(track.RunTimeTicks.Value).TotalSeconds : null;

    #endregion
}
