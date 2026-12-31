// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Globalization;
using System.Text.Json;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The library of LMS from its database queries: artists, albums, tracks, genres and saved playlists, their indexes,
/// the information of an album and the editing of the saved playlists. The albums query has no format, so an album
/// takes the one of its first track, read once per album until the library changes: an album carries it once read, and
/// the pages of albums do not wait to read it.
/// </summary>
internal sealed class LmsLibrary
{
    #region Constants

    /// <summary>
    /// The fields of the albums of the library
    /// </summary>
    private const string AlbumTags = "alyjKS";

    /// <summary>
    /// The fields of the tracks of the library and of the saved playlists
    /// </summary>
    private const string TrackTags = "adltcKiqes";

    /// <summary>
    /// The fields of the tracks of an album that its information gathers: duration, format, sample rate, bits per
    /// sample, address, date of addition and number of discs of the album
    /// </summary>
    private const string InfoTags = "doTIuDq";

    /// <summary>
    /// The field of the tracks added to a saved playlist: their address
    /// </summary>
    private const string UrlTags = "u";

    /// <summary>
    /// The fields of the first track of an album that give the format of the album: sample rate, bits per sample and
    /// format
    /// </summary>
    private const string FormatTags = "TIo";

    #endregion

    #region Fields

    /// <summary>
    /// The requests to LMS
    /// </summary>
    private readonly LmsCalls _calls;

    /// <summary>
    /// The formats of the albums read, by the id of the album
    /// </summary>
    private readonly AlbumFormatCache _formats;

    /// <summary>
    /// The end of the last scan of the library, as the server status gives it
    /// </summary>
    private string? _lastScan;

    #endregion

    #region Constructor

    /// <summary>
    /// Reads the library through <paramref name="calls"/>
    /// </summary>
    /// <param name="calls">The requests to LMS</param>
    public LmsLibrary(LmsCalls calls)
    {
        this._calls = calls;
        this._formats = new AlbumFormatCache(this.ReadFormatAsync);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// A page of all the artists
    /// </summary>
    /// <param name="offset">The index of the first artist of the page</param>
    /// <param name="count">The artists of the page at most</param>
    /// <param name="sort">The order asked: by name only; null for the one of LMS</param>
    /// <param name="filter">The text the names hold, as the search of LMS matches it; null for all</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The page</returns>
    public Task<Page<Artist>> GetArtistsAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        NameOnly("artists", sort);
        return this.ArtistsAsync(Filtered(Array.Empty<string>(), filter), offset, count, cancellationToken);
    }

    /// <summary>
    /// A page of all the albums, in the <c>sort</c> of the albums query: album, artistalbum or yearalbum
    /// </summary>
    /// <param name="offset">The index of the first album of the page</param>
    /// <param name="count">The albums of the page at most</param>
    /// <param name="sort">The order asked; null for the one of LMS</param>
    /// <param name="filter">The text the albums hold, as the search of LMS matches it; null for all</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The page</returns>
    public Task<Page<Album>> GetAlbumsAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        return this.AlbumsAsync(Filtered(AlbumOrder(sort), filter), offset, count, cancellationToken);
    }

    /// <summary>
    /// A page of all the tracks, in the <c>sort</c> of the titles query: title or albumtrack
    /// </summary>
    /// <param name="offset">The index of the first track of the page</param>
    /// <param name="count">The tracks of the page at most</param>
    /// <param name="sort">The order asked; null for the one of LMS</param>
    /// <param name="filter">The text the titles hold, as the search of LMS matches it; null for all</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The page</returns>
    public Task<Page<Track>> GetTracksAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        string[] filters = sort switch
        {
            null => Array.Empty<string>(),
            LibrarySort.Name => new string[] { "sort:title" },
            LibrarySort.Album => new string[] { "sort:albumtrack" },
            _ => throw Unsorted("tracks", sort.Value),
        };
        return this.TracksAsync(Filtered(filters, filter), offset, count, cancellationToken);
    }

    /// <summary>
    /// A page of all the genres
    /// </summary>
    /// <param name="offset">The index of the first genre of the page</param>
    /// <param name="count">The genres of the page at most</param>
    /// <param name="sort">The order asked: by name only; null for the one of LMS</param>
    /// <param name="filter">The text the names hold, as the search of LMS matches it; null for all</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The page</returns>
    public Task<Page<Genre>> GetGenresAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        NameOnly("genres", sort);
        return this.GenresAsync(Filtered(Array.Empty<string>(), filter), offset, count, cancellationToken);
    }

    /// <summary>
    /// Where each initial letter starts in the list of the artists
    /// </summary>
    /// <param name="sort">The order asked: by name only; null for the one of LMS</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The letters</returns>
    public Task<IReadOnlyList<IndexLetter>> GetArtistIndexAsync(LibrarySort? sort, CancellationToken cancellationToken)
    {
        NameOnly("artists", sort);
        return this.IndexAsync("artists", Array.Empty<string>(), cancellationToken);
    }

    /// <summary>
    /// Where each initial letter starts in the list of the albums: LMS indexes them by the first key of their order,
    /// the title, the artist, or the year, which has no letters
    /// </summary>
    /// <param name="sort">The order asked; null for the one of LMS</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The letters</returns>
    public Task<IReadOnlyList<IndexLetter>> GetAlbumIndexAsync(LibrarySort? sort, CancellationToken cancellationToken)
    {
        return this.IndexAsync("albums", AlbumOrder(sort), cancellationToken);
    }

    /// <summary>
    /// Where each initial letter starts in the list of the genres
    /// </summary>
    /// <param name="sort">The order asked: by name only; null for the one of LMS</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The letters</returns>
    public Task<IReadOnlyList<IndexLetter>> GetGenreIndexAsync(LibrarySort? sort, CancellationToken cancellationToken)
    {
        NameOnly("genres", sort);
        return this.IndexAsync("genres", Array.Empty<string>(), cancellationToken);
    }

    /// <summary>
    /// A page of all the saved playlists
    /// </summary>
    /// <param name="offset">The index of the first playlist of the page</param>
    /// <param name="count">The playlists of the page at most</param>
    /// <param name="sort">The order asked: by name only; null for the one of LMS</param>
    /// <param name="filter">The text the names hold, as the search of LMS matches it; null for all</param>
    /// <param name="cancellationToken">Stops the queries</param>
    /// <returns>The page</returns>
    public Task<Page<Playlist>> GetPlaylistsAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        NameOnly("playlists", sort);
        return this.PlaylistsAsync(Filtered(Array.Empty<string>(), filter), offset, count, cancellationToken);
    }

    /// <summary>
    /// Forgets the formats of the albums when the library changes: while LMS scans it, and when a scan ended since the
    /// last server status
    /// </summary>
    /// <param name="status">The server status</param>
    public void TakeServerStatus(LmsServerStatus status)
    {
        if (status.Rescan == true || status.LastScan != Interlocked.Exchange(ref this._lastScan, status.LastScan))
            this._formats.Clear();
    }

    /// <summary>
    /// An artist with a page of its albums
    /// </summary>
    /// <param name="artistRef">The reference of the artist</param>
    /// <param name="offset">The index of the first album of the page</param>
    /// <param name="count">The albums of the page at most</param>
    /// <param name="cancellationToken">Stops the queries</param>
    /// <returns>The artist and its albums</returns>
    /// <exception cref="ControlException">No such artist: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<ArtistDetail> GetArtistAsync(
        string artistRef, int offset, int count, CancellationToken cancellationToken)
    {
        LibraryRef artist = LmsLibraryRef.Parse(artistRef, LmsLibraryRef.Artist);
        return new ArtistDetail(
            await this.ArtistAsync(artist.Term, cancellationToken),
            await this.AlbumsAsync(new string[] { artist.Term }, offset, count, cancellationToken));
    }

    /// <summary>
    /// The artist of an album with a page of its other albums, by title, those it is the album artist of and that are
    /// not compilations, read whole to leave the album out. Without the unified list of artists LMS counts the artists
    /// of the tracks as album artists, and the albums of Various Artists are the compilations.
    /// </summary>
    /// <param name="albumRef">The reference of the album</param>
    /// <param name="offset">The index of the first album of the page, among the others</param>
    /// <param name="count">The albums at most</param>
    /// <param name="cancellationToken">Stops the queries</param>
    /// <returns>The artist and its other albums</returns>
    /// <exception cref="ControlException">No such album, or an album without artist: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<ArtistDetail> GetArtistAlbumsAsync(string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        LibraryRef album = LmsLibraryRef.Parse(albumRef, LmsLibraryRef.Album);
        LmsAlbum first = await this.FirstAlbumAsync(album, cancellationToken);
        string artist = LibraryRef.TermOf(LmsLibraryRef.Artist, first.ArtistId)
                        ?? throw LibraryLists.NoArtist(albumRef);
        Artist known = await this.ArtistAsync(artist, cancellationToken);
        string[] filters = { artist, "role_id:ALBUMARTIST", "compilation:0", "sort:album" };
        IReadOnlyList<Album> albums = await LibraryLists.AllAsync(
            (index, size) => this.AlbumsAsync(filters, index, size, cancellationToken));
        return new ArtistDetail(known, new Page<Album>(0, albums.Count, albums)).Without(album.Term, offset, count);
    }

    /// <summary>
    /// An album with a page of its tracks in the order of the album
    /// </summary>
    /// <param name="albumRef">The reference of the album</param>
    /// <param name="offset">The index of the first track of the page</param>
    /// <param name="count">The tracks of the page at most</param>
    /// <param name="cancellationToken">Stops the queries</param>
    /// <returns>The album and its tracks</returns>
    /// <exception cref="ControlException">No such album: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<AlbumDetail> GetAlbumAsync(string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        LibraryRef album = LmsLibraryRef.Parse(albumRef, LmsLibraryRef.Album);
        LmsAlbum first = await this.FirstAlbumAsync(album, cancellationToken);
        if (first.Id is not null)
            await this._formats.GetAsync(first.Id, cancellationToken);
        return new AlbumDetail(
            this.AlbumOf(first),
            await this.TracksAsync(new string[] { album.Term, "sort:tracknum" }, offset, count, cancellationToken));
    }

    /// <summary>
    /// The information of an album. The year comes with the album; the rest is gathered from all its tracks. Their
    /// format is the album's when they share codec, sample rate and bits, mixed otherwise; the album was added when its
    /// first track was; the folder is the one that holds the files of the tracks, which only local files have.
    /// </summary>
    /// <param name="albumRef">The reference of the album</param>
    /// <param name="cancellationToken">Stops the queries</param>
    /// <returns>The information</returns>
    /// <exception cref="ControlException">No such album: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<AlbumInfo> GetAlbumInfoAsync(string albumRef, CancellationToken cancellationToken)
    {
        LibraryRef album = LmsLibraryRef.Parse(albumRef, LmsLibraryRef.Album);
        LmsAlbum first = await this.FirstAlbumAsync(album, cancellationToken);
        IReadOnlyList<LmsTrack> tracks = await this.AllTracksAsync([album.Term], InfoTags, cancellationToken);

        int? discs = null;
        if (int.TryParse(tracks.FirstOrDefault()?.DiscCount, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedDiscs) && parsedDiscs > 0)
            discs = parsedDiscs;

        return AlbumInfo.FromTracks(this.AlbumOf(first).Year, discs, [.. tracks.Select(TrackInfoOf)]);
    }

    /// <summary>
    /// A genre with a page of its albums
    /// </summary>
    /// <param name="genreRef">The reference of the genre</param>
    /// <param name="offset">The index of the first album of the page</param>
    /// <param name="count">The albums of the page at most</param>
    /// <param name="cancellationToken">Stops the queries</param>
    /// <returns>The genre and its albums</returns>
    /// <exception cref="ControlException">No such genre: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<GenreDetail> GetGenreAsync(string genreRef, int offset, int count, CancellationToken cancellationToken)
    {
        LibraryRef genre = LmsLibraryRef.Parse(genreRef, LmsLibraryRef.Genre);
        LmsGenreList found = await this._calls.CallAsync(token => this._calls.Rpc.GetGenresAsync(0, 1, new string[] { genre.Term }, token), cancellationToken);
        LmsGenre first = found.Genres?.FirstOrDefault() ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown genre {genreRef}");
        return new GenreDetail(GenreOf(first), await this.AlbumsAsync(new string[] { genre.Term }, offset, count, cancellationToken));
    }

    /// <summary>
    /// A saved playlist with a page of its tracks: the tracks carry the name of the playlist, so one query reads both
    /// </summary>
    /// <param name="playlistRef">The reference of the playlist</param>
    /// <param name="offset">The index of the first track of the page</param>
    /// <param name="count">The tracks of the page at most</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The playlist and its tracks</returns>
    /// <exception cref="ControlException">No such playlist: <see cref="ControlErrorKind.NotFound"/></exception>
    public async Task<PlaylistDetail> GetPlaylistAsync(string playlistRef, int offset, int count, CancellationToken cancellationToken)
    {
        LibraryRef playlist = LmsLibraryRef.Parse(playlistRef, LmsLibraryRef.Playlist);
        LmsPlaylistTrackList tracks = await this._calls.CallAsync(
            token => this._calls.Rpc.GetPlaylistTracksAsync(playlist.Id, offset, Math.Clamp(count, 0, LmsCalls.MaxPage), TrackTags, token), cancellationToken);
        string name = tracks.PlaylistTitle ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown playlist {playlistRef}");
        List<Track> items = (tracks.Tracks ?? Array.Empty<LmsTrack>()).Select(TrackOf).ToList();
        return new PlaylistDetail(new Playlist(playlist.Term, name, tracks.Count, null, true, false), new Page<Track>(offset, tracks.Count ?? 0, items));
    }

    /// <summary>
    /// Creates an empty saved playlist; LMS answers a name already taken with the playlist that has it, which stays as
    /// it is
    /// </summary>
    /// <param name="name">The name of the playlist</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The playlist created</returns>
    /// <exception cref="ControlException">The name is taken: <see cref="ControlErrorKind.PlaylistExists"/></exception>
    public async Task<Playlist> CreatePlaylistAsync(string name, CancellationToken cancellationToken)
    {
        LmsPlaylistNaming created = await this._calls.CallAsync(token => this._calls.Rpc.CreatePlaylistAsync(name, token), cancellationToken);
        if (created.OverwrittenPlaylistId is not null)
            throw LibraryLists.PlaylistExists(name);

        string id = created.PlaylistId ?? throw new ControlException(ControlErrorKind.Failed, "LMS did not create the playlist");
        return new Playlist(new LibraryRef(LmsLibraryRef.Playlist, id).Term, name, 0, null, true, false);
    }

    /// <summary>
    /// Refuses the name of another playlist. LMS names the file of a playlist without the characters a file name cannot
    /// have, so different names, as <c>Rock/Pop</c> and <c>Rock Pop</c>, are the same playlist: only LMS knows it.
    /// </summary>
    /// <param name="name">The name</param>
    /// <param name="renamedRef">
    /// The reference of the playlist that takes the name; <see langword="null"/> for a new one
    /// </param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <exception cref="ControlException">The name is taken: <see cref="ControlErrorKind.PlaylistExists"/></exception>
    public Task CheckPlaylistNameAsync(string name, string? renamedRef, CancellationToken cancellationToken)
    {
        string? renamed = renamedRef is null ? null : LmsLibraryRef.Parse(renamedRef, LmsLibraryRef.Playlist).Id;
        return this._calls.CallAsync(
            async token =>
            {
                // LMS tries a name only on a playlist: a new one takes the first there is
                string? tried = renamed
                    ?? (await this._calls.Rpc.GetPlaylistsAsync(0, 1, [], "u", token)).Playlists?.FirstOrDefault()?.Id;
                if (tried is null)
                    return;

                string? taken = (await this._calls.Rpc.TryPlaylistNameAsync(tried, name, token)).OverwrittenPlaylistId;
                if (taken is not null && taken != renamed)
                    throw LibraryLists.PlaylistExists(name);
            },
            cancellationToken);
    }

    /// <summary>
    /// Edits a saved playlist. The tracks added are those of the library: one <c>playlists edit cmd:add</c> each, which
    /// LMS skips for a track the playlist already has.
    /// </summary>
    /// <param name="edit">The edit</param>
    /// <param name="cancellationToken">Stops the requests</param>
    public Task EditPlaylistAsync(PlaylistEdit edit, CancellationToken cancellationToken)
    {
        string playlist = LmsLibraryRef.Parse(edit.PlaylistRef, LmsLibraryRef.Playlist).Id;
        return this._calls.CallAsync(
            async token =>
            {
                switch (edit)
                {
                    case PlaylistEdit.Rename rename:
                        await this._calls.Rpc.RenamePlaylistAsync(playlist, rename.Name, token);
                        break;
                    case PlaylistEdit.Delete:
                        await this._calls.Rpc.DeletePlaylistAsync(playlist, token);
                        break;
                    case PlaylistEdit.MoveTrack move:
                        await this._calls.Rpc.MovePlaylistTrackAsync(playlist, move.From, move.To, token);
                        break;
                    case PlaylistEdit.RemoveTrack remove:
                        await this._calls.Rpc.DeletePlaylistTrackAsync(playlist, remove.Index, token);
                        break;
                    case PlaylistEdit.AddTracks add:
                        IReadOnlyList<string> urls = await this.UrlsAsync(LmsLibraryRef.Parse(
                            add.Ref, LmsLibraryRef.Track, LmsLibraryRef.Album, LmsLibraryRef.Artist, LmsLibraryRef.Playlist), token);
                        if (urls.Count == 0)
                            throw new ControlException(ControlErrorKind.NotFound, $"{add.Ref} has no tracks");
                        foreach (string url in urls)
                            await this._calls.Rpc.AddPlaylistTrackAsync(playlist, url, token);
                        break;
                    default:
                        throw new ControlException(ControlErrorKind.NotSupported, $"LMS does not take {edit.GetType().Name}");
                }
            },
            cancellationToken);
    }

    /// <summary>
    /// A page of the artists <paramref name="filters"/> select
    /// </summary>
    /// <param name="filters">The filters of the query</param>
    /// <param name="offset">The index of the first artist of the page</param>
    /// <param name="count">The artists of the page at most</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The page</returns>
    public async Task<Page<Artist>> ArtistsAsync(IReadOnlyList<string> filters, int offset, int count, CancellationToken cancellationToken)
    {
        LmsArtistList list = await this._calls.CallAsync(
            token => this._calls.Rpc.GetArtistsAsync(offset, Math.Clamp(count, 0, LmsCalls.MaxPage), filters, token), cancellationToken);
        return new Page<Artist>(offset, list.Count ?? 0, (list.Artists ?? Array.Empty<LmsArtist>()).Select(ArtistOf).ToList());
    }

    /// <summary>
    /// A page of the genres <paramref name="filters"/> select
    /// </summary>
    /// <param name="filters">The filters of the query</param>
    /// <param name="offset">The index of the first genre of the page</param>
    /// <param name="count">The genres of the page at most</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The page</returns>
    public async Task<Page<Genre>> GenresAsync(IReadOnlyList<string> filters, int offset, int count, CancellationToken cancellationToken)
    {
        LmsGenreList list = await this._calls.CallAsync(
            token => this._calls.Rpc.GetGenresAsync(offset, Math.Clamp(count, 0, LmsCalls.MaxPage), filters, token), cancellationToken);
        return new Page<Genre>(offset, list.Count ?? 0, (list.Genres ?? Array.Empty<LmsGenre>()).Select(GenreOf).ToList());
    }

    /// <summary>
    /// A page of the albums <paramref name="filters"/> select, each with its format once read
    /// </summary>
    /// <param name="filters">The filters of the query</param>
    /// <param name="offset">The index of the first album of the page</param>
    /// <param name="count">The albums of the page at most</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The page</returns>
    public async Task<Page<Album>> AlbumsAsync(IReadOnlyList<string> filters, int offset, int count, CancellationToken cancellationToken)
    {
        LmsAlbumList list = await this._calls.CallAsync(
            token => this._calls.Rpc.GetAlbumsAsync(offset, Math.Clamp(count, 0, LmsCalls.MaxPage), filters, AlbumTags, token), cancellationToken);
        return new Page<Album>(offset, list.Count ?? 0, (list.Albums ?? Array.Empty<LmsAlbum>()).Select(this.AlbumOf).ToList());
    }

    /// <summary>
    /// The formats of albums of the library, each the one of its first track; an album without tracks has none
    /// </summary>
    /// <param name="albumRefs">The references of the albums</param>
    /// <param name="cancellationToken">Stops the queries</param>
    /// <returns>The formats, in the order of the references</returns>
    /// <exception cref="ControlException">A reference is not of an album: <see cref="ControlErrorKind.NotFound"/></exception>
    public Task<IReadOnlyList<AlbumFormat>> GetAlbumFormatsAsync(IReadOnlyList<string> albumRefs, CancellationToken cancellationToken)
    {
        LibraryRef[] albums = [.. albumRefs.Select(albumRef => LmsLibraryRef.Parse(albumRef, LmsLibraryRef.Album))];
        return this._formats.GetAsync(albums, cancellationToken);
    }

    /// <summary>
    /// The album of the library with a title, by an artist when given, among those the search of the title finds
    /// </summary>
    /// <param name="title">The title of the album</param>
    /// <param name="artist">The artist of the album; null for any</param>
    /// <param name="cancellationToken">Stops the queries</param>
    /// <returns>The album; null when the search does not find it</returns>
    public async Task<Album?> FindAlbumAsync(string title, string? artist, CancellationToken cancellationToken)
    {
        LmsAlbumList list = await this._calls.CallAsync(
            token => this._calls.Rpc.GetAlbumsAsync(0, LmsCalls.MaxPage, new string[] { $"search:{title}" }, AlbumTags, token), cancellationToken);
        LmsAlbum? found = (list.Albums ?? Array.Empty<LmsAlbum>()).FirstOrDefault(album => (album.Album ?? "") == title && (artist is null || album.Artist == artist));
        return found is null ? null : this.AlbumOf(found);
    }

    /// <summary>
    /// A page of the tracks <paramref name="filters"/> select
    /// </summary>
    /// <param name="filters">The filters of the query</param>
    /// <param name="offset">The index of the first track of the page</param>
    /// <param name="count">The tracks of the page at most</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The page</returns>
    public async Task<Page<Track>> TracksAsync(IReadOnlyList<string> filters, int offset, int count, CancellationToken cancellationToken)
    {
        LmsTrackList list = await this._calls.CallAsync(
            token => this._calls.Rpc.GetTracksAsync(offset, Math.Clamp(count, 0, LmsCalls.MaxPage), filters, TrackTags, token), cancellationToken);
        return new Page<Track>(offset, list.Count ?? 0, (list.Tracks ?? Array.Empty<LmsTrack>()).Select(TrackOf).ToList());
    }

    /// <summary>
    /// A page of the saved playlists <paramref name="filters"/> select. LMS lists the playlists without their tracks,
    /// so each playlist of the page counts its own.
    /// </summary>
    /// <param name="filters">The filters of the query</param>
    /// <param name="offset">The index of the first playlist of the page</param>
    /// <param name="count">The playlists of the page at most</param>
    /// <param name="cancellationToken">Stops the queries</param>
    /// <returns>The page</returns>
    public async Task<Page<Playlist>> PlaylistsAsync(IReadOnlyList<string> filters, int offset, int count, CancellationToken cancellationToken)
    {
        LmsSavedPlaylistList list = await this._calls.CallAsync(
            token => this._calls.Rpc.GetPlaylistsAsync(offset, Math.Clamp(count, 0, LmsCalls.MaxPage), filters, "u", token), cancellationToken);

        // The track counts of the playlists are read together
        List<LmsSavedPlaylist> saved = new List<LmsSavedPlaylist>();
        List<Task<LmsPlaylistTrackList>> counting = new List<Task<LmsPlaylistTrackList>>();
        foreach (LmsSavedPlaylist playlist in list.Playlists ?? Array.Empty<LmsSavedPlaylist>())
        {
            if (playlist.Id is null)
                continue;

            string id = playlist.Id;
            saved.Add(playlist);
            counting.Add(this._calls.CallAsync(token => this._calls.Rpc.GetPlaylistTracksAsync(id, 0, 0, "", token), cancellationToken));
        }
        LmsPlaylistTrackList[] counts = await Task.WhenAll(counting);

        List<Playlist> playlists = new List<Playlist>(saved.Count);
        for (int index = 0; index < saved.Count; index++)
        {
            string id = saved[index].Id!;
            playlists.Add(new Playlist(new LibraryRef(LmsLibraryRef.Playlist, id).Term, saved[index].Name ?? id, counts[index].Count, null, true, false));
        }
        return new Page<Playlist>(offset, list.Count ?? 0, playlists);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// An album of the library
    /// </summary>
    /// <param name="album">The reference of the album</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The album</returns>
    /// <exception cref="ControlException">No such album: <see cref="ControlErrorKind.NotFound"/></exception>
    private async Task<LmsAlbum> FirstAlbumAsync(LibraryRef album, CancellationToken cancellationToken)
    {
        LmsAlbumList found = await this._calls.CallAsync(
            token => this._calls.Rpc.GetAlbumsAsync(0, 1, [album.Term], AlbumTags, token), cancellationToken);
        return found.Albums?.FirstOrDefault()
            ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown album {album.Term}");
    }

    /// <summary>
    /// All the tracks <paramref name="filters"/> select
    /// </summary>
    /// <param name="filters">The filters of the tracks</param>
    /// <param name="tags">The fields of the tracks</param>
    /// <param name="cancellationToken">Stops the queries</param>
    /// <returns>The tracks</returns>
    private Task<IReadOnlyList<LmsTrack>> AllTracksAsync(
        IReadOnlyList<string> filters, string tags, CancellationToken cancellationToken)
    {
        return LibraryLists.AllAsync(async (index, size) =>
        {
            LmsTrackList list = await this._calls.CallAsync(
                token => this._calls.Rpc.GetTracksAsync(
                    index, Math.Min(size, LmsCalls.MaxPage), filters, tags, token),
                cancellationToken);
            return new Page<LmsTrack>(index, list.Count ?? 0, list.Tracks ?? Array.Empty<LmsTrack>());
        });
    }

    /// <summary>
    /// An artist of the library
    /// </summary>
    /// <param name="artist">The term of the artist</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The artist</returns>
    /// <exception cref="ControlException">No such artist: <see cref="ControlErrorKind.NotFound"/></exception>
    private async Task<Artist> ArtistAsync(string artist, CancellationToken cancellationToken)
    {
        LmsArtistList found = await this._calls.CallAsync(token => this._calls.Rpc.GetArtistsAsync(0, 1, new string[] { artist }, token), cancellationToken);
        LmsArtist first = found.Artists?.FirstOrDefault() ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown artist {artist}");
        return ArtistOf(first);
    }

    /// <summary>
    /// Where each initial letter starts in the list of <paramref name="command"/> that <paramref name="filters"/>
    /// select and order, from the index of LMS: the count of the items each of its characters starts. The Various
    /// Artists LMS puts first fall under <c>#</c>, and the years of the albums by year have no letters.
    /// </summary>
    /// <param name="command">The query of the list</param>
    /// <param name="filters">The filters of the query</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The letters, in the order of the list</returns>
    private async Task<IReadOnlyList<IndexLetter>> IndexAsync(string command, IReadOnlyList<string> filters, CancellationToken cancellationToken)
    {
        LmsIndexList index = await this._calls.CallAsync(token => this._calls.Rpc.GetIndexAsync(command, filters, token), cancellationToken);
        List<KeyValuePair<string, int>> counts = new List<KeyValuePair<string, int>>();

        foreach (IReadOnlyList<JsonElement> entry in index.Entries ?? Array.Empty<IReadOnlyList<JsonElement>>())
        {
            // LMS writes a digit as a number, and a count as a number or a string
            string key = entry[0].ValueKind == JsonValueKind.String ? entry[0].GetString()! : entry[0].GetRawText();
            int count = entry[1].ValueKind == JsonValueKind.String
                ? int.Parse(entry[1].GetString()!, NumberStyles.None, CultureInfo.InvariantCulture)
                : entry[1].GetInt32();
            counts.Add(new KeyValuePair<string, int>(key, count));
        }
        return IndexLetter.FromCounts(counts);
    }

    /// <summary>
    /// Reads the format of the first track of an album by disc and number
    /// </summary>
    /// <param name="id">The id of the album</param>
    /// <param name="cancellationToken">Stops the query</param>
    /// <returns>The format</returns>
    private async Task<TrackFormat> ReadFormatAsync(string id, CancellationToken cancellationToken)
    {
        string[] filters = { new LibraryRef(LmsLibraryRef.Album, id).Term, "sort:tracknum" };
        LmsTrackList first = await this._calls.CallAsync(
            token => this._calls.Rpc.GetTracksAsync(0, 1, filters, FormatTags, token), cancellationToken);
        LmsTrack? track = first.Tracks?.FirstOrDefault();
        return new TrackFormat(CodecOf(track?.Type), track?.SampleRate, track?.SampleSize);
    }

    /// <summary>
    /// The addresses of the tracks of an item of the library, in its order: an album by disc and number, an artist by
    /// album, disc and number, a saved playlist in its own
    /// </summary>
    /// <param name="item">A track, an album, an artist or a saved playlist</param>
    /// <param name="cancellationToken">Stops the queries</param>
    /// <returns>The addresses</returns>
    private async Task<IReadOnlyList<string>> UrlsAsync(LibraryRef item, CancellationToken cancellationToken)
    {
        string[] filters = item.Key switch
        {
            LmsLibraryRef.Album => new string[] { item.Term, "sort:tracknum" },
            LmsLibraryRef.Artist => new string[] { item.Term, "sort:albumtrack" },
            _ => new string[] { item.Term },
        };
        IReadOnlyList<LmsTrack> tracks = item.Key == LmsLibraryRef.Playlist
            ? await LibraryLists.AllAsync(async (index, size) =>
            {
                LmsPlaylistTrackList list = await this._calls.Rpc.GetPlaylistTracksAsync(
                    item.Id, index, Math.Min(size, LmsCalls.MaxPage), UrlTags, cancellationToken);
                return new Page<LmsTrack>(index, list.Count ?? 0, list.Tracks ?? Array.Empty<LmsTrack>());
            })
            : await this.AllTracksAsync(filters, UrlTags, cancellationToken);
        return [.. tracks.Select(track => track.Url).OfType<string>()];
    }

    /// <summary>
    /// The terms of the order of the albums: the <c>sort</c> of the albums query, album, artistalbum or yearalbum; none
    /// for the order of LMS
    /// </summary>
    /// <param name="sort">The order asked; null for the one of LMS</param>
    /// <returns>The terms</returns>
    private static string[] AlbumOrder(LibrarySort? sort)
    {
        return sort switch
        {
            null => Array.Empty<string>(),
            LibrarySort.Name => new string[] { "sort:album" },
            LibrarySort.Artist => new string[] { "sort:artistalbum" },
            LibrarySort.Year => new string[] { "sort:yearalbum" },
            _ => throw Unsorted("albums", sort.Value),
        };
    }

    /// <summary>
    /// The terms of a query of a list with the search of <paramref name="filter"/>
    /// </summary>
    /// <param name="terms">The terms of the order</param>
    /// <param name="filter">The text searched; null for all the items</param>
    /// <returns>The terms</returns>
    private static string[] Filtered(string[] terms, string? filter)
    {
        return filter is null ? terms : [.. terms, $"search:{filter}"];
    }

    /// <summary>
    /// Refuses an order other than by name for a list LMS sorts only by name
    /// </summary>
    /// <param name="list">The list, for the message</param>
    /// <param name="sort">The order asked; null for the one of the list</param>
    private static void NameOnly(string list, LibrarySort? sort)
    {
        if (sort is not null && sort.Value != LibrarySort.Name)
            throw Unsorted(list, sort.Value);
    }

    /// <summary>
    /// The refusal of an order LMS does not sort <paramref name="list"/> by
    /// </summary>
    /// <param name="list">The list, for the message</param>
    /// <param name="sort">The order asked</param>
    /// <returns>The refusal</returns>
    private static ControlException Unsorted(string list, LibrarySort sort)
    {
        return new ControlException(ControlErrorKind.NotSupported, $"LMS does not sort the {list} by {sort}");
    }

    /// <summary>
    /// <paramref name="artist"/> in the common model
    /// </summary>
    /// <param name="artist">An artist of the library</param>
    /// <returns>The artist</returns>
    private static Artist ArtistOf(LmsArtist artist)
    {
        return new Artist(new LibraryRef(LmsLibraryRef.Artist, artist.Id ?? "").Term, artist.Name ?? "", null, false);
    }

    /// <summary>
    /// <paramref name="album"/> in the common model, with its format once read; LMS gives the year 0 to an album
    /// without one
    /// </summary>
    /// <param name="album">An album of the library</param>
    /// <returns>The album</returns>
    private Album AlbumOf(LmsAlbum album)
    {
        int? year = null;
        if (int.TryParse(album.Year, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) && parsed > 0)
            year = parsed;

        return this._formats.WithFormat(
            new Album(
                new LibraryRef(LmsLibraryRef.Album, album.Id ?? "").Term,
                album.Album ?? "",
                album.Artist,
                year,
                LmsImageKey.Of(album),
                false,
                ArtistRef: LibraryRef.TermOf(LmsLibraryRef.Artist, album.ArtistId)),
            album.Id);
    }

    /// <summary>
    /// <paramref name="track"/> of the library or of a saved playlist in the common model
    /// </summary>
    /// <param name="track">A track of the library or of a saved playlist</param>
    /// <returns>The track, with its disc only when the album has more than one</returns>
    private static Track TrackOf(LmsTrack track)
    {
        int? number = null;
        if (int.TryParse(track.TrackNumber, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedNumber))
            number = parsedNumber;
        int? disc = null;
        if (int.TryParse(track.DiscCount, NumberStyles.None, CultureInfo.InvariantCulture, out int discs) && discs > 1
            && int.TryParse(track.Disc, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedDisc))
            disc = parsedDisc;

        return new Track(
            new LibraryRef(LmsLibraryRef.Track, track.Id ?? "").Term,
            track.Title ?? track.Url ?? "",
            track.Artist ?? track.AlbumArtist,
            track.Album,
            track.Duration,
            number,
            disc,
            LmsImageKey.Of(track),
            false,
            LibraryRef.TermOf(LmsLibraryRef.Album, track.AlbumId),
            LibraryRef.TermOf(LmsLibraryRef.Artist, track.ArtistId));
    }

    /// <summary>
    /// What the information of an album gathers from <paramref name="track"/>, with the path of a local file
    /// </summary>
    /// <param name="track">A track of the album</param>
    /// <returns>The information of the track</returns>
    private static TrackInfo TrackInfoOf(LmsTrack track)
    {
        return new TrackInfo(
            new TrackFormat(CodecOf(track.Type), track.SampleRate, track.SampleSize),
            track.Duration,
            track.AddedTime.HasValue ? DateTimeOffset.FromUnixTimeSeconds(track.AddedTime.Value) : null,
            Uri.TryCreate(track.Url, UriKind.Absolute, out Uri? url) && url.IsFile ? url.LocalPath : null);
    }

    /// <summary>
    /// <paramref name="genre"/> in the common model
    /// </summary>
    /// <param name="genre">A genre of the library</param>
    /// <returns>The genre</returns>
    private static Genre GenreOf(LmsGenre genre)
    {
        return new Genre(new LibraryRef(LmsLibraryRef.Genre, genre.Id ?? "").Term, genre.Name ?? "", false);
    }

    /// <summary>
    /// The codec of a content type of LMS, as its <c>types.conf</c> names it: <c>flc</c> is FLAC, <c>alc</c> ALAC and
    /// <c>mp4</c>, which LMS keeps apart from the lossless <c>alc</c>, AAC; the other types are their names
    /// </summary>
    /// <param name="type">The content type, from the tag <c>o</c></param>
    /// <returns>The codec; <see langword="null"/> without a type</returns>
    private static string? CodecOf(string? type)
    {
        if (string.IsNullOrEmpty(type))
            return null;

        switch (type)
        {
            case "flc":
            case "fec":
            case "ogf":
                return "FLAC";
            case "alc":
                return "ALAC";
            case "aif":
                return "AIFF";
            case "mp4":
                return "AAC";
            case "ops":
                return "OPUS";
            case "wvp":
                return "WAVPACK";
            case "wmal":
            case "wmap":
                return "WMA";
            default:
                return type.ToUpperInvariant();
        }
    }

    #endregion
}
