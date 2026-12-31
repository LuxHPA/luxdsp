// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.RoonBroker;
using LuxHPA.RoonBroker.Api;
using LuxDsp.Control;
using System.Globalization;
using Album = LuxDsp.Control.Album;
using AlbumFormat = LuxDsp.Control.AlbumFormat;
using Playlist = LuxDsp.Control.Playlist;
using Track = LuxDsp.Control.Track;

namespace LuxDsp.Sources.Roon;

/// <summary>
/// The library of the profile of the settings, the internet radio and the playing of their items
/// </summary>
/// <remarks>
/// The artists are the main performers of the albums, by name or by plays; the albums by title, artist, date of
/// release, date of import or plays; the tracks by title, album, artist, date of release, date of import or plays; the
/// genres those in use, in the tree of the Core; the playlists those of the Core, by name. Lists of the library are virtual queries of
/// the Core read a page at a time; genres, playlists, playlist tracks, album tracks and the stations of the internet
/// radio come whole and are cut here. The search and the filters of the lists filter the virtual queries with the text
/// of the Core, and the genres and the playlists by name. The letters of a list follow its order, and an order whose
/// first key is not a name or a title has none. The references are <c>artist:</c>, <c>album:</c> and <c>track:</c> with the id
/// of the item in the library, <c>genre:</c> with the name of the genre, <c>playlist:</c> and <c>station:</c> with
/// the id of the playlist or of the station in hexadecimal. The new music is the albums by date of import, the last
/// imported first; the recently played the albums of the last plays of the history of the profile. A track of an
/// album played from plays now and the tracks after it are queued; a genre plays its albums by title. The radio of a
/// track, an album, an artist, a genre or a playlist is the Roon Radio of the item, which plays now on the zone.
/// </remarks>
public sealed partial class RoonPlayerControl
{
    #region Constants

    /// <summary>
    /// The items of a page of a virtual query of the Core
    /// </summary>
    private const int QueryPageSize = 100;

    /// <summary>
    /// The most albums of the recently played
    /// </summary>
    private const int RecentAlbums = 100;

    /// <summary>
    /// The most plays of the history the recently played albums are read from
    /// </summary>
    private const int RecentPlays = 5000;

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public Task<Page<Artist>> GetArtistsAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        this.ArtistsAsync(MainPerformers(sort, filter), offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> GetAlbumsAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        this.AlbumsAsync(new AlbumQueryCriteria { Ordering = AlbumsBy(sort), TextFilter = filter }, offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Track>> GetTracksAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        this.TracksAsync(new TrackQueryCriteria { TextFilter = filter, Ordering = TracksBy(sort) }, offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Genre>> GetGenresAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        if (sort is not null)
            throw Unsorted(sort.Value);

        return this.GenresAsync(filter, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetArtistIndexAsync(LibrarySort? sort, CancellationToken cancellationToken)
    {
        PerformerQueryCriteria criteria = MainPerformers(sort, null);
        return this.CallAsync(async (session, token) =>
        {
            if (!Alphabetical(sort))
                return [];

            await using RoonVirtualQuery<PerformerLite> query = await session.Service<Library>().OpenPerformerQueryAsync(
                this._profileId, criteria, QueryPageSize, token);
            return await IndexAsync(query, token);
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetAlbumIndexAsync(LibrarySort? sort, CancellationToken cancellationToken)
    {
        AlbumQueryOrdering ordering = AlbumsBy(sort);
        return this.CallAsync(async (session, token) =>
        {
            if (!Alphabetical(sort))
                return [];

            await using RoonVirtualQuery<AlbumLite> query = await session.Service<Library>().OpenAlbumQueryAsync(
                this._profileId, new AlbumQueryCriteria { Ordering = ordering }, QueryPageSize, token);
            return await IndexAsync(query, token);
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetGenreIndexAsync(LibrarySort? sort, CancellationToken cancellationToken)
    {
        throw new ControlException(ControlErrorKind.NotSupported, "Roon does not index its genres");
    }

    /// <inheritdoc/>
    public Task<Page<Playlist>> GetPlaylistsAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        if (sort is not (null or LibrarySort.Name))
            throw Unsorted(sort.Value);

        return this.PlaylistsAsync(filter, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<Artist>> SearchArtistsAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        this.KeyOf(playerId);
        return this.ArtistsAsync(MainPerformers(LibrarySort.Name, text), offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<Album>> SearchAlbumsAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        this.KeyOf(playerId);
        return this.AlbumsAsync(new AlbumQueryCriteria { Ordering = AlbumsBy(LibrarySort.Name), TextFilter = text }, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<Track>> SearchTracksAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        this.KeyOf(playerId);
        return this.TracksAsync(new TrackQueryCriteria { TextFilter = text, Ordering = TracksBy(LibrarySort.Name) }, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<Playlist>> SearchPlaylistsAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        this.KeyOf(playerId);
        return this.PlaylistsAsync(text, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<Genre>> SearchGenresAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        this.KeyOf(playerId);
        return this.GenresAsync(text, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<Album>> GetNewMusicAsync(int offset, int count, CancellationToken cancellationToken) =>
        this.AlbumsAsync(
            new AlbumQueryCriteria { Ordering = new AlbumQueryOrdering { Ordering = AlbumOrdering.ImportDate, Direction = OrderingDirection.Descending } },
            offset,
            count,
            cancellationToken);

    /// <inheritdoc/>
    /// <remarks>
    /// The albums of the last plays of the history of the profile, the last played first, up to
    /// <see cref="RecentAlbums"/> albums among the last <see cref="RecentPlays"/> plays
    /// </remarks>
    public Task<Page<Album>> GetRecentlyPlayedAsync(int offset, int count, CancellationToken cancellationToken) =>
        this.CallAsync(async (session, token) =>
        {
            await using RoonVirtualQuery<HistoryPlay> plays = await session.Service<Library>().OpenHistoryQueryAsync(
                this._profileId,
                new HistoryQueryCriteria { Ordering = new HistoryQueryOrdering { Ordering = HistoryOrdering.DatePlayed, Direction = OrderingDirection.Descending } },
                QueryPageSize,
                token);
            List<Album> albums = new List<Album>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < Math.Min(plays.Count, RecentPlays) && albums.Count < RecentAlbums; index += QueryPageSize)
            {
                IReadOnlyList<Album?> played = await plays.ReadAsync(
                    index, QueryPageSize, play => play.Track?.Album is AlbumLite album && album.AlbumId is not null ? AlbumOf(album) : null, token);
                foreach (Album? album in played)
                {
                    if (albums.Count == RecentAlbums)
                        break;

                    if (album is not null && seen.Add(album.Ref))
                        albums.Add(album);
                }
            }

            return new Page<Album>(offset, albums.Count, [.. Slice(albums, offset, count)]);
        }, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> GetFavoriteAlbumsAsync(string playerId, int offset, int count, CancellationToken cancellationToken)
    {
        this.KeyOf(playerId);
        return this.AlbumsAsync(new AlbumQueryCriteria { Ordering = AlbumsBy(LibrarySort.Name), RequireIsFavorite = true }, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<CatalogDetail> GetRadioAsync(string playerId, int offset, int count, CancellationToken cancellationToken)
    {
        this.KeyOf(playerId);
        return new CatalogDetail(await this.StationsAsync(offset, count, cancellationToken));
    }

    /// <inheritdoc/>
    public Task<ArtistDetail> GetArtistAsync(string artistRef, int offset, int count, CancellationToken cancellationToken)
    {
        long id = IdOf(artistRef, "artist");
        return this.CallAsync(async (session, token) =>
        {
            await using RoonResult<PerformerLite> performer = await session.Service<Library>().GetPerformerLiteAsync(id, token);
            PerformerLite value = Found(performer, artistRef);
            return new ArtistDetail(
                ArtistOf(value),
                await this.AlbumPageAsync(
                    session, new AlbumQueryCriteria { Ordering = AlbumsBy(LibrarySort.Name), RequireMainPerformers = [value] }, offset, count, token));
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<AlbumDetail> GetAlbumAsync(string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        long id = IdOf(albumRef, "album");
        return this.CallAsync(async (session, token) =>
        {
            Library library = session.Service<Library>();
            await using RoonResult<AlbumLite> album = await library.GetAlbumLiteAsync(id, token);
            AlbumLite value = Found(album, albumRef);
            await using RoonResult<LuxHPA.RoonBroker.Api.Album> tracks = await library.GetAlbumAsync(value, GetAlbumMode.Basic, token);
            IReadOnlyList<LuxHPA.RoonBroker.Api.Track> all = tracks.Value?.Tracks ?? [];
            return new AlbumDetail(AlbumOf(value), new Page<Track>(offset, all.Count, [.. Slice(all, offset, count).Select(TrackOf)]));
        }, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>The artist is the first main performer of the album, with its albums by title</remarks>
    public async Task<ArtistDetail> GetArtistAlbumsAsync(string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        long id = IdOf(albumRef, "album");
        string artistRef = await this.CallAsync(async (session, token) =>
        {
            await using RoonResult<AlbumLite> album = await session.Service<Library>().GetAlbumLiteAsync(id, token);
            AlbumLite value = Found(album, albumRef);
            return ArtistRef(value) ?? throw LibraryLists.NoArtist(albumRef);
        }, cancellationToken);
        ArtistDetail artist = await this.GetArtistAsync(artistRef, 0, 0, cancellationToken);
        IReadOnlyList<Album> albums = await LibraryLists.AllAsync(
            async (index, size) => (await this.GetArtistAsync(artistRef, index, size, cancellationToken)).Albums);
        return (artist with { Albums = new Page<Album>(0, albums.Count, albums) }).Without(albumRef, offset, count);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The albums the Core finds similar for the profile, of the library and of the streaming services, as the Roon
    /// apps show them under an album, without those of its main performers
    /// </remarks>
    public async Task<Page<Album>> GetSimilarAlbumsAsync(string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        long id = IdOf(albumRef, "album");
        List<Album> albums = await this.CallAsync(async (session, token) =>
        {
            Library library = session.Service<Library>();
            await using RoonResult<AlbumLite> album = await library.GetAlbumLiteAsync(id, token);
            AlbumLite value = Found(album, albumRef);
            HashSet<long?> performers = [.. (value.MainPerformers ?? []).Select(performer => performer.PerformerId)];
            await using RoonResult<OneBoxSimilarAlbums> similar = await library.GetOneBoxSimilarAlbumsAsync(value, this._profileId, token);

            return (similar.Value?.Albums ?? [])
                .Where(other => !(other.MainPerformers ?? []).Any(performer => performers.Contains(performer.PerformerId)))
                .Select(AlbumOf)
                .ToList();
        }, cancellationToken);
        return Page<Album>.Of(albums, offset, count);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The album gives its year, the original release before the release, its format, its date of import and its
    /// loudness range, which the Core has only for an album of the library it analysed. Its discs give the tracks and
    /// the duration; an album of a streaming service may come without them, and then its tracks give them. The folder
    /// is the one of the files of the tracks, which only an album of local files has.
    /// </remarks>
    public Task<AlbumInfo> GetAlbumInfoAsync(string albumRef, CancellationToken cancellationToken)
    {
        long id = IdOf(albumRef, "album");
        return this.CallAsync(async (session, token) =>
        {
            Library library = session.Service<Library>();
            await using RoonResult<AlbumLite> album = await library.GetAlbumLiteAsync(id, token);
            AlbumLite value = Found(album, albumRef);
            await using RoonResult<LuxHPA.RoonBroker.Api.Album> full = await library.GetAlbumAsync(value, GetAlbumMode.Basic, token);
            IReadOnlyList<LuxHPA.RoonBroker.Api.Track> tracks = full.Value?.Tracks ?? [];
            string? path = null;

            if (value.Source == MediaSource.Local && tracks.Count > 0)
            {
                await using RoonResult<IReadOnlyList<ExtendedTrackInfo>> files = await library.GetExtendedTrackInfoAsync(
                    [.. tracks.Select(track => track.TrackId).OfType<long>()], token);
                path = AlbumInfo.FolderOf((files.Value ?? []).Select(file => file.UserVisiblePath).OfType<string>().Where(file => file.Length > 0));
            }

            return AlbumInfoOf(value, tracks, path);
        }, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>The format of each album is the one its pages carry</remarks>
    public Task<IReadOnlyList<AlbumFormat>> GetAlbumFormatsAsync(IReadOnlyList<string> albumRefs, CancellationToken cancellationToken)
    {
        long[] ids = [.. albumRefs.Select(albumRef => IdOf(albumRef, "album"))];
        return this.CallAsync<IReadOnlyList<AlbumFormat>>(async (session, token) =>
        {
            Library library = session.Service<Library>();
            List<AlbumFormat> formats = new List<AlbumFormat>(ids.Length);

            for (int index = 0; index < ids.Length; index++)
            {
                await using RoonResult<AlbumLite> album = await library.GetAlbumLiteAsync(ids[index], token);
                Album? listed = album.Value is AlbumLite value ? AlbumOf(value) : null;
                formats.Add(new AlbumFormat(albumRefs[index], listed?.Codec, listed?.SampleRate, listed?.BitDepth, listed?.MixedFormats == true));
            }

            return formats;
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<GenreDetail> GetGenreAsync(string genreRef, int offset, int count, CancellationToken cancellationToken)
    {
        string name = ValueOf(genreRef, "genre");
        return new GenreDetail(new Genre(genreRef, name, true), await this.AlbumsAsync(GenreAlbums(name), offset, count, cancellationToken));
    }

    /// <inheritdoc/>
    public Task<PlaylistDetail> GetPlaylistAsync(string playlistRef, int offset, int count, CancellationToken cancellationToken)
    {
        byte[] id = HexOf(playlistRef, "playlist");
        return this.CallAsync(async (session, token) =>
        {
            await using RoonResult<LuxHPA.RoonBroker.Api.Playlist> playlist = await session.Service<Playlists>().GetPlaylistAsync(id, token);
            LuxHPA.RoonBroker.Api.Playlist value = Found(playlist, playlistRef);
            await using RoonQuery<PlaylistItem> items = await value.OpenItemsQueryAsync(this._profileId, new PlaylistItemQueryCriteria(), token);
            IReadOnlyList<PlaylistItem> all = items.Items;
            return new PlaylistDetail(
                PlaylistOf(value),
                new Page<Track>(offset, all.Count, [.. Slice(all, offset, count).Select(item => TrackOf(item.Track!))]));
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<PlayResult> PlayAsync(string playerId, ItemPlay play, CancellationToken cancellationToken)
    {
        RoonDeviceKey key = this.KeyOf(playerId);
        if (play.From is not null && play.Action != ItemAction.PlayNow)
            throw new ControlException(ControlErrorKind.NotSupported, "only playing now starts from a track");

        await this.CallAsync(async (session, token) =>
        {
            RoonOwnedZone zone = session.OwnedZone(key);
            if (play.Action == ItemAction.StartRadio)
            {
                await this.StartRadioAsync(session, zone, play.Ref, token);
            }
            else
            {
                await this.PlayItemAsync(session, zone, play, token);
            }

            return true;
        }, cancellationToken);
        return new PlayResult(play.Action is ItemAction.PlayNow or ItemAction.StartRadio or ItemAction.PlayShuffled ? ActionOutcome.NowPlaying : ActionOutcome.None);
    }

    /// <inheritdoc/>
    public Task CheckPlaylistNameAsync(string name, string? renamedRef, CancellationToken cancellationToken) =>
        LibraryLists.CheckFreeAsync(this, name, renamedRef, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>The playlist belongs to the profile of the settings; a name already used by another playlist is refused</remarks>
    public Task<Playlist> CreatePlaylistAsync(string name, CancellationToken cancellationToken) =>
        this.CallAsync(async (session, token) =>
        {
            await using RoonResult<LuxHPA.RoonBroker.Api.Playlist> created = await session.Service<Playlists>().CreatePlaylistAsync(this._profileId, name, token);
            return PlaylistOf(created.Value ?? throw new ControlException(ControlErrorKind.Failed, "Roon did not create the playlist"));
        }, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>
    /// Only the playlists the Core marks as writable take edits; a new name already used by another playlist is refused.
    /// The tracks are those of <see cref="GetPlaylistAsync"/> by index: a track moving up goes before the track at its
    /// new index, one moving down after it. A removal completes once the Core pushes the playlist without the track. The
    /// Core adds a track, an album or an artist as itself, and a playlist as its tracks.
    /// </remarks>
    public Task EditPlaylistAsync(PlaylistEdit edit, CancellationToken cancellationToken)
    {
        byte[] id = HexOf(edit.PlaylistRef, "playlist");
        return this.CallAsync(async (session, token) =>
        {
            Playlists playlists = session.Service<Playlists>();
            await using RoonResult<LuxHPA.RoonBroker.Api.Playlist> playlist = await playlists.GetPlaylistAsync(id, token);
            LuxHPA.RoonBroker.Api.Playlist value = Found(playlist, edit.PlaylistRef);
            switch (edit)
            {
                case PlaylistEdit.Rename rename:
                    await playlists.RenameAsync(value, rename.Name, token);
                    break;
                case PlaylistEdit.Delete:
                    await playlists.DeleteAsync(value, token);
                    break;
                case PlaylistEdit.MoveTrack move:
                {
                    if (move.From == move.To)
                        break;

                    await using RoonQuery<PlaylistItem> items = await value.OpenItemsQueryAsync(this._profileId, new PlaylistItemQueryCriteria(), token);
                    IReadOnlyList<PlaylistItem> all = items.Items;
                    await playlists.MoveItemAsync(
                        value,
                        PlaylistItemAt(all, move.From),
                        move.To > move.From ? InsertionPoint.After : InsertionPoint.Before,
                        PlaylistItemAt(all, move.To),
                        token);
                    break;
                }
                case PlaylistEdit.RemoveTrack remove:
                {
                    await using RoonQuery<PlaylistItem> items = await value.OpenItemsQueryAsync(this._profileId, new PlaylistItemQueryCriteria(), token);
                    PlaylistItem item = PlaylistItemAt(items.Items, remove.Index);
                    long? removed = item.PlaylistItemId;
                    long version = session.Version;
                    await playlists.RemoveItemsAsync(value, [item], token);
                    while (items.Items.Any(candidate => candidate.PlaylistItemId == removed))
                        version = await session.WaitForChangeAsync(version, token);
                    break;
                }
                case PlaylistEdit.AddTracks add:
                    await this.AddTracksAsync(session, value, add.Ref, token);
                    break;
                default:
                    throw new ControlException(ControlErrorKind.NotSupported, $"Roon does not take {edit.GetType().Name}");
            }

            return true;
        }, cancellationToken);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The refusal of an order Roon does not sort a list by
    /// </summary>
    /// <param name="sort">The order asked</param>
    /// <returns>The refusal</returns>
    private static ControlException Unsorted(LibrarySort sort) =>
        new ControlException(ControlErrorKind.NotSupported, $"Roon does not sort the list by {sort}");

    /// <summary>
    /// Whether the first key of an order is a name or a title, which the letters of a list follow
    /// </summary>
    /// <param name="sort">The order; <see langword="null"/> for the first one, by name</param>
    /// <returns>Whether the list has letters in that order</returns>
    private static bool Alphabetical(LibrarySort? sort) => sort is null or LibrarySort.Name or LibrarySort.Artist or LibrarySort.Album;

    /// <summary>
    /// Where each initial letter starts in a list of the library. The Core gives the first characters of the
    /// navigation keys of the items in the order of the characters, folded to lower case; a key skips the leading
    /// articles and punctuation. A letter starts at the first item whose key starts with it, and <c>#</c> starts the
    /// list when the first letter does not.
    /// </summary>
    /// <param name="characters">The first characters the Core gives</param>
    /// <param name="startOf">The index of the first item whose key starts with a character</param>
    /// <returns>The letters, in the order of the list</returns>
    private static async Task<IReadOnlyList<IndexLetter>> IndexOfAsync(IReadOnlyList<char> characters, Func<char, Task<int>> startOf)
    {
        List<IndexLetter> letters = new List<IndexLetter>();

        foreach (char character in characters)
        {
            char letter = char.ToUpperInvariant(character);
            if (letter >= 'A' && letter <= 'Z')
                letters.Add(new IndexLetter(letter, await startOf(character)));
        }

        if (letters.Count > 0 && letters[0].Offset > 0)
            letters.Insert(0, new IndexLetter('#', 0));

        return letters;
    }

    /// <summary>
    /// Where each initial letter starts in a list of the library
    /// </summary>
    /// <param name="query">The query of the list</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <typeparam name="T">The items of the list</typeparam>
    /// <returns>The letters, in the order of the list</returns>
    private static async Task<IReadOnlyList<IndexLetter>> IndexAsync<T>(RoonVirtualQuery<T> query, CancellationToken cancellationToken) where T : RoonObject
    {
        return await IndexOfAsync(await query.FirstCharactersAsync(cancellationToken),
            character => query.IndexOfFirstCharacterAsync(character, cancellationToken));
    }

    /// <summary>
    /// The order of the albums of the Core for an order of the list: the title, the main performer, the date of release
    /// oldest first, the date of import newest first, or the plays most played first
    /// </summary>
    /// <param name="sort">The order; <see langword="null"/> for the first one, by title</param>
    /// <returns>The ordering</returns>
    /// <exception cref="ControlException">Roon does not sort the albums by <paramref name="sort"/></exception>
    private static AlbumQueryOrdering AlbumsBy(LibrarySort? sort) => sort switch
    {
        null or LibrarySort.Name => new AlbumQueryOrdering { Ordering = AlbumOrdering.Title },
        LibrarySort.Artist => new AlbumQueryOrdering { Ordering = AlbumOrdering.MainPerformerName },
        LibrarySort.Year => new AlbumQueryOrdering { Ordering = AlbumOrdering.Date, Direction = OrderingDirection.Ascending },
        LibrarySort.Added => new AlbumQueryOrdering { Ordering = AlbumOrdering.ImportDate, Direction = OrderingDirection.Descending },
        LibrarySort.MostPlayed => new AlbumQueryOrdering { Ordering = AlbumOrdering.MostPlayed, Direction = OrderingDirection.Descending },
        _ => throw Unsorted(sort.Value),
    };

    /// <summary>
    /// The albums of a genre, by title
    /// </summary>
    /// <param name="name">The name of the genre</param>
    /// <returns>The criteria</returns>
    private static AlbumQueryCriteria GenreAlbums(string name) => new AlbumQueryCriteria { Ordering = AlbumsBy(LibrarySort.Name), RequireGenres = [name] };

    /// <summary>
    /// The order of the performers of the Core for an order of the list: the name, or the plays most played first
    /// </summary>
    /// <param name="sort">The order; <see langword="null"/> for the first one, by name</param>
    /// <returns>The ordering</returns>
    /// <exception cref="ControlException">Roon does not sort the artists by <paramref name="sort"/></exception>
    private static PerformerQueryOrdering ArtistsBy(LibrarySort? sort) => sort switch
    {
        null or LibrarySort.Name => new PerformerQueryOrdering { Ordering = PerformerOrdering.Name },
        LibrarySort.MostPlayed => new PerformerQueryOrdering { Ordering = PerformerOrdering.MostPlayed, Direction = OrderingDirection.Descending },
        _ => throw Unsorted(sort.Value),
    };

    /// <summary>
    /// The main performers of the albums that match <paramref name="text"/>, in the order of the list
    /// </summary>
    /// <param name="sort">The order; <see langword="null"/> for the first one, by name</param>
    /// <param name="text">The text searched; <see langword="null"/> for all</param>
    /// <returns>The criteria</returns>
    /// <exception cref="ControlException">Roon does not sort the artists by <paramref name="sort"/></exception>
    private static PerformerQueryCriteria MainPerformers(LibrarySort? sort, string? text) =>
        new PerformerQueryCriteria { RequireIsMainPerformer = true, TextFilter = text, Ordering = ArtistsBy(sort) };

    /// <summary>
    /// The order of the tracks of the Core for an order of the list: the title, the album, the artist of the album, the
    /// date of release oldest first, the date of import newest first or the plays most played first
    /// </summary>
    /// <param name="sort">The order; <see langword="null"/> for the first one, by title</param>
    /// <returns>The ordering</returns>
    /// <exception cref="ControlException">Roon does not sort the tracks by <paramref name="sort"/></exception>
    private static TrackQueryOrdering TracksBy(LibrarySort? sort) => sort switch
    {
        null or LibrarySort.Name => new TrackQueryOrdering { Ordering = TrackOrdering.TrackTitle },
        LibrarySort.Album => new TrackQueryOrdering { Ordering = TrackOrdering.AlbumTitle },
        LibrarySort.Artist => new TrackQueryOrdering { Ordering = TrackOrdering.AlbumPerformedBy },
        LibrarySort.Year => new TrackQueryOrdering { Ordering = TrackOrdering.Date, Direction = OrderingDirection.Ascending },
        LibrarySort.Added => new TrackQueryOrdering { Ordering = TrackOrdering.ImportDate, Direction = OrderingDirection.Descending },
        LibrarySort.MostPlayed => new TrackQueryOrdering { Ordering = TrackOrdering.PlayCount, Direction = OrderingDirection.Descending },
        _ => throw Unsorted(sort.Value),
    };

    /// <summary>
    /// The value of a reference of <paramref name="kind"/>
    /// </summary>
    /// <param name="reference">The reference</param>
    /// <param name="kind">Its kind</param>
    /// <returns>The value</returns>
    /// <exception cref="ControlException">The reference is not of that kind</exception>
    private static string ValueOf(string reference, string kind)
    {
        if (!reference.StartsWith(kind + ":", StringComparison.Ordinal) || reference.Length == kind.Length + 1)
            throw new ControlException(ControlErrorKind.NotFound, $"unknown {kind} {reference}");

        return reference.Substring(kind.Length + 1);
    }

    /// <summary>
    /// The id in the library of a reference of <paramref name="kind"/>
    /// </summary>
    /// <param name="reference">The reference</param>
    /// <param name="kind">Its kind</param>
    /// <returns>The id</returns>
    /// <exception cref="ControlException">The reference is not of that kind, or its value is not an id</exception>
    private static long IdOf(string reference, string kind) =>
        long.TryParse(ValueOf(reference, kind), NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            ? id
            : throw new ControlException(ControlErrorKind.NotFound, $"unknown {kind} {reference}");

    /// <summary>
    /// The hexadecimal id of a reference of <paramref name="kind"/>
    /// </summary>
    /// <param name="reference">The reference</param>
    /// <param name="kind">Its kind</param>
    /// <returns>The id</returns>
    /// <exception cref="ControlException">The reference is not of that kind, or its value is not hexadecimal</exception>
    private static byte[] HexOf(string reference, string kind)
    {
        try
        {
            return Convert.FromHexString(ValueOf(reference, kind));
        }
        catch (FormatException error)
        {
            throw new ControlException(ControlErrorKind.NotFound, $"unknown {kind} {reference}", error);
        }
    }

    /// <summary>
    /// The item the Core found
    /// </summary>
    /// <param name="item">The answer of the Core</param>
    /// <param name="reference">The reference of the item</param>
    /// <typeparam name="T">The item</typeparam>
    /// <returns>The item</returns>
    /// <exception cref="ControlException">The Core found none: <see cref="ControlErrorKind.NotFound"/></exception>
    private static T Found<T>(RoonResult<T> item, string reference) where T : RoonObject =>
        item.Value ?? throw new ControlException(
            ControlErrorKind.NotFound, $"unknown {reference.Split(':')[0]} {reference}");

    /// <summary>
    /// The items of <paramref name="items"/> from <paramref name="offset"/>, at most <paramref name="count"/> and
    /// <see cref="MaxPage"/>
    /// </summary>
    /// <param name="items">The items</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items</param>
    /// <typeparam name="T">The items</typeparam>
    /// <returns>The slice</returns>
    private static IEnumerable<T> Slice<T>(IEnumerable<T> items, int offset, int count) =>
        items.Skip(Math.Max(0, offset)).Take(Math.Clamp(count, 0, MaxPage));

    /// <summary>
    /// The reference of a track, <see langword="null"/> without an id
    /// </summary>
    /// <param name="track">The track</param>
    /// <returns>The reference</returns>
    private static string? TrackRef(TrackLite? track) =>
        track?.TrackId is long id ? string.Create(CultureInfo.InvariantCulture, $"track:{id}") : null;

    /// <summary>
    /// The reference of an album, <see langword="null"/> without an id
    /// </summary>
    /// <param name="album">The album</param>
    /// <returns>The reference</returns>
    private static string? AlbumRef(AlbumLite? album) =>
        album?.AlbumId is long id ? string.Create(CultureInfo.InvariantCulture, $"album:{id}") : null;

    /// <summary>
    /// The reference of the first main performer of an album, <see langword="null"/> without one
    /// </summary>
    /// <param name="album">The album</param>
    /// <returns>The reference</returns>
    private static string? ArtistRef(AlbumLite? album) =>
        album?.MainPerformers?.FirstOrDefault()?.PerformerId is long id ? string.Create(CultureInfo.InvariantCulture, $"artist:{id}") : null;

    /// <summary>
    /// A performer as an artist
    /// </summary>
    /// <param name="performer">The performer</param>
    /// <returns>The artist</returns>
    private static Artist ArtistOf(PerformerLite performer) => new Artist(
        string.Create(CultureInfo.InvariantCulture, $"artist:{performer.PerformerId}"),
        performer.Name ?? "",
        ImageKeyOf(performer.Photo ?? performer.Avatar),
        true);

    /// <summary>
    /// An album of the library as an album, with its format: the codec of the files, which a streaming service or an
    /// unknown format does not have, the sample rate and the bits; none of them when its tracks have different formats
    /// </summary>
    /// <param name="album">The album</param>
    /// <returns>The album of the model</returns>
    internal static Album AlbumOf(AlbumLite album)
    {
        LuxHPA.RoonBroker.Api.AlbumFormat? format = album.AlbumFormat;
        bool mixed = format?.IsMixed == true;
        string? codec = null;

        if (!mixed && format?.Format is FileFormat known
            && known is not (FileFormat.Unknown or FileFormat.Qobuz or FileFormat.Tidal or FileFormat.KKBox))
            codec = known.ToString().ToUpperInvariant();

        return new Album(
            AlbumRef(album) ?? "",
            album.Title ?? "",
            PerformedBy(album),
            null,
            ImageKeyOf(album.Image),
            true,
            false,
            ArtistRef(album),
            codec,
            mixed ? null : format?.SampleRate,
            mixed ? null : format?.BitsPerSample,
            mixed);
    }

    /// <summary>
    /// A track of the library as a track; the disc only on an album of more discs
    /// </summary>
    /// <param name="track">The track</param>
    /// <returns>The track of the model</returns>
    private static Track TrackOf(TrackLite track) => new Track(
        TrackRef(track) ?? "",
        track.Title ?? "",
        PerformedBy(track.Album),
        track.Album?.Title,
        track.LengthSeconds,
        track.TrackNumber,
        track.Album?.MediaCount > 1 ? track.MediaNumber : null,
        ImageKeyOf(track.Album?.Image),
        true,
        AlbumRef(track.Album),
        ArtistRef(track.Album));

    /// <summary>
    /// A track of an album of the library or of a streaming service as a track; the disc only on an album of more
    /// discs
    /// </summary>
    /// <param name="track">The track</param>
    /// <returns>The track of the model</returns>
    private static Track TrackOf(LuxHPA.RoonBroker.Api.Track track) => new Track(
        track.TrackId is long id ? string.Create(CultureInfo.InvariantCulture, $"track:{id}") : "",
        track.Title ?? "",
        PerformedBy(track.Album),
        track.Album?.Title,
        track.LengthSeconds,
        track.TrackNumber,
        track.Album?.MediaCount > 1 ? track.MediaNumber : null,
        ImageKeyOf(track.Album?.Image),
        true,
        AlbumRef(track.Album),
        ArtistRef(track.Album));

    /// <summary>
    /// A playlist of the Core as a playlist
    /// </summary>
    /// <param name="playlist">The playlist</param>
    /// <returns>The playlist of the model</returns>
    private static Playlist PlaylistOf(LuxHPA.RoonBroker.Api.Playlist playlist) => new Playlist(
        "playlist:" + Convert.ToHexString(playlist.PlaylistId ?? []),
        playlist.Name ?? "",
        playlist.ItemCount,
        ImageKeyOf(playlist.CoverImage ?? playlist.Images?.FirstOrDefault()),
        playlist.IsReadOnly == false,
        true);

    /// <summary>
    /// The item of a playlist at <paramref name="index"/>
    /// </summary>
    /// <param name="items">The items of the playlist</param>
    /// <param name="index">The index of the item</param>
    /// <returns>The item</returns>
    /// <exception cref="ControlException">The playlist has no item at <paramref name="index"/></exception>
    private static PlaylistItem PlaylistItemAt(IReadOnlyList<PlaylistItem> items, int index) =>
        items.ElementAtOrDefault(index) ?? throw LibraryLists.NoTrack(index);

    /// <summary>
    /// What the Core knows of an album, for its sheet of information. The album gives its year, the original release
    /// before the release, its format as <see cref="AlbumOf(AlbumLite)"/> reads it, its date of import and its loudness
    /// range; its discs give the tracks and the duration, or its tracks when it comes without discs.
    /// </summary>
    /// <param name="album">The album</param>
    /// <param name="tracks">The tracks of the album</param>
    /// <param name="path">The folder of the files of the tracks; <see langword="null"/> without local files</param>
    /// <returns>The information</returns>
    private static AlbumInfo AlbumInfoOf(AlbumLite album, IReadOnlyList<LuxHPA.RoonBroker.Api.Track> tracks, string? path)
    {
        IReadOnlyList<Disc> discs = album.Discs ?? [];
        Album listed = AlbumOf(album);
        int? year = (album.OriginalReleaseDate ?? album.ReleaseDate)?.Year;
        double? duration = null;
        int? trackCount = null;
        int? discCount = null;

        if (discs.Count > 0)
        {
            duration = discs.Sum(disc => disc.LengthSeconds ?? 0);
            trackCount = discs.Sum(disc => disc.TrackCount ?? 0);
            discCount = discs.Count;
        }
        else if (tracks.Count > 0)
        {
            duration = tracks.Sum(track => track.LengthSeconds ?? 0);
            trackCount = tracks.Count;
            discCount = tracks.Select(track => track.MediaNumber).Distinct().Count();
        }

        return new AlbumInfo(
            year,
            duration,
            trackCount,
            discCount,
            listed.Codec,
            listed.SampleRate,
            listed.BitDepth,
            listed.MixedFormats,
            album.ImportDate is DateTime imported ? new DateTimeOffset(imported) : null,
            path,
            album.LoudnessRange);
    }

    /// <summary>
    /// Adds at the end of a playlist the tracks of a track, an album, an artist or a playlist
    /// </summary>
    /// <param name="session">The session of the connected Core</param>
    /// <param name="playlist">The playlist</param>
    /// <param name="reference">The reference of the item</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes once the Core added the tracks</returns>
    private async Task AddTracksAsync(
        RoonSession session, LuxHPA.RoonBroker.Api.Playlist playlist, string reference, CancellationToken cancellationToken)
    {
        Playlists playlists = session.Service<Playlists>();
        Library library = session.Service<Library>();
        string kind = reference.Split(':')[0];
        switch (kind)
        {
            case "track":
            {
                await using RoonResult<TrackLite> track = await library.GetTrackLiteAsync(IdOf(reference, kind), cancellationToken);
                await playlists.InsertTracksAsync(playlist, [Found(track, reference)], cancellationToken);
                break;
            }
            case "album":
            {
                await using RoonResult<AlbumLite> album = await library.GetAlbumLiteAsync(IdOf(reference, kind), cancellationToken);
                await playlists.InsertAlbumsAsync(playlist, [Found(album, reference)], cancellationToken);
                break;
            }
            case "artist":
            {
                await using RoonResult<PerformerLite> artist = await library.GetPerformerLiteAsync(IdOf(reference, kind), cancellationToken);
                await playlists.InsertPerformersAsync(playlist, [Found(artist, reference)], cancellationToken);
                break;
            }
            case "playlist":
            {
                await using RoonResult<LuxHPA.RoonBroker.Api.Playlist> source = await playlists.GetPlaylistAsync(HexOf(reference, kind), cancellationToken);
                await using RoonQuery<PlaylistItem> items = await Found(source, reference).OpenItemsQueryAsync(
                    this._profileId, new PlaylistItemQueryCriteria(), cancellationToken);
                List<TrackLite> tracks = [.. items.Items.Select(item => item.Track).OfType<TrackLite>()];
                if (tracks.Count == 0)
                    throw new ControlException(ControlErrorKind.NotFound, $"{reference} has no tracks");

                await playlists.InsertTracksAsync(playlist, tracks, cancellationToken);
                break;
            }
            default:
                throw new ControlException(ControlErrorKind.NotSupported, $"Roon does not add {reference} to a playlist");
        }
    }

    /// <summary>
    /// Plays an item now, next or at the end of the queue of the zone of a player: a track, an album, from one of its
    /// tracks too, an artist, a genre, its albums by title, a playlist, from one of its tracks too, or a station. An
    /// album, an artist, a genre or a playlist also plays now shuffled.
    /// </summary>
    /// <param name="session">The session of the connected Core</param>
    /// <param name="zone">The zone of the player</param>
    /// <param name="play">What plays</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes once the Core took the item</returns>
    private async Task PlayItemAsync(RoonSession session, RoonOwnedZone zone, ItemPlay play, CancellationToken cancellationToken)
    {
        PlayParameters parameters = ParametersOf(play.Action);
        string kind = play.Ref.Split(':')[0];
        if (play.Action == ItemAction.PlayShuffled && kind is not ("album" or "artist" or "genre" or "playlist"))
            throw new ControlException(ControlErrorKind.NotSupported, $"Roon does not shuffle {play.Ref}");

        // Playing now replaces the queue, as LMS loads its playlist, once the item is found
        bool replaces = play.Action is ItemAction.PlayNow or ItemAction.PlayShuffled;
        switch (kind)
        {
            case "track":
                await (await zone.PlayTrackAsync(
                    IdOf(play.Ref, kind), this._profileId, parameters, replaces, cancellationToken)).DisposeAsync();
                break;
            case "album":
                if (play.From is int from)
                {
                    await this.PlayAlbumFromAsync(session, zone, play.Ref, from, parameters, cancellationToken);
                }
                else
                {
                    await (await zone.PlayAlbumAsync(
                        IdOf(play.Ref, kind), this._profileId, parameters, false, false, replaces,
                        cancellationToken)).DisposeAsync();
                }

                break;
            case "artist":
                await (await zone.PlayPerformerAsync(
                    IdOf(play.Ref, kind), this._profileId, parameters, false, replaces,
                    cancellationToken)).DisposeAsync();
                break;
            case "genre":
                AlbumQueryCriteria genre = GenreAlbums(ValueOf(play.Ref, kind));
                if ((await this.AlbumPageAsync(session, genre, 0, 0, cancellationToken)).Total == 0)
                    throw new ControlException(ControlErrorKind.NotFound, $"{play.Ref} has no albums");
                await (await zone.PlayAlbumQueryAsync(
                    this._profileId, parameters, genre, replaces, cancellationToken)).DisposeAsync();
                break;
            case "playlist":
                byte[] playlistId = HexOf(play.Ref, kind);
                long? fromItem = null;
                if (play.From is int index)
                    fromItem = await this.PlaylistItemIdAsync(session, playlistId, play.Ref, index, cancellationToken);

                await (await zone.PlayPlaylistAsync(
                    playlistId, this._profileId, parameters, fromItem, replaces, cancellationToken)).DisposeAsync();
                break;
            case "station":
                if (play.Action != ItemAction.PlayNow)
                    throw new ControlException(ControlErrorKind.NotSupported, "a station of Roon only plays now");

                await (await zone.PlayChannelAsync(
                    HexOf(play.Ref, kind), this._profileId, replaces, cancellationToken)).DisposeAsync();
                break;
            default:
                throw new ControlException(ControlErrorKind.NotSupported, $"Roon does not play {play.Ref}");
        }
    }

    /// <summary>
    /// How the Core plays an item for an action: now, next or at the end of the queue, and shuffled
    /// </summary>
    /// <param name="action">The action</param>
    /// <returns>The parameters</returns>
    private static PlayParameters ParametersOf(ItemAction action) => new PlayParameters
    {
        Priority = action switch
        {
            ItemAction.PlayNext => PlayPriority.Next,
            ItemAction.AddToQueue => PlayPriority.Queue,
            _ => PlayPriority.Now,
        },
        Shuffle = action == ItemAction.PlayShuffled ? true : null,
    };

    /// <summary>
    /// Plays an album now from one of its tracks in place of the queue, queueing the tracks after it
    /// </summary>
    /// <param name="session">The session of the connected Core</param>
    /// <param name="zone">The zone of the player</param>
    /// <param name="albumRef">The reference of the album</param>
    /// <param name="from">The index of the track the playing starts from</param>
    /// <param name="parameters">How the first track plays</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes once the Core took the tracks</returns>
    /// <exception cref="ControlException">The album is unknown, or has no track at <paramref name="from"/></exception>
    private async Task PlayAlbumFromAsync(
        RoonSession session, RoonOwnedZone zone, string albumRef, int from, PlayParameters parameters, CancellationToken cancellationToken)
    {
        IReadOnlyList<long> trackIds;
        Library library = session.Service<Library>();

        await using (RoonResult<AlbumLite> album = await library.GetAlbumLiteAsync(IdOf(albumRef, "album"), cancellationToken))
        await using (RoonResult<LuxHPA.RoonBroker.Api.Album> tracks = await library.GetAlbumAsync(
                         Found(album, albumRef),
                         GetAlbumMode.Basic,
                         cancellationToken))
        {
            trackIds = [.. (tracks.Value?.Tracks ?? []).Skip(from).Select(
                track => track.TrackId ?? throw new ControlException(
                    ControlErrorKind.NotFound, $"{albumRef} has a track without an id"))];
        }

        if (trackIds.Count == 0)
            throw new ControlException(ControlErrorKind.NotFound, $"the album has no track {from}");

        await (await zone.PlayTrackAsync(
            trackIds[0], this._profileId, parameters, true, cancellationToken)).DisposeAsync();
        foreach (long trackId in trackIds.Skip(1))
            await (await zone.PlayTrackAsync(
                trackId, this._profileId, new PlayParameters { Priority = PlayPriority.Queue }, false,
                cancellationToken)).DisposeAsync();
    }

    /// <summary>
    /// The id of the item of a playlist at <paramref name="index"/>
    /// </summary>
    /// <param name="session">The session of the connected Core</param>
    /// <param name="playlistId">The id of the playlist</param>
    /// <param name="playlistRef">The reference of the playlist</param>
    /// <param name="index">The index of the item</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The id of the item</returns>
    /// <exception cref="ControlException">The playlist is unknown, or has no item at <paramref name="index"/></exception>
    private async Task<long> PlaylistItemIdAsync(
        RoonSession session, byte[] playlistId, string playlistRef, int index, CancellationToken cancellationToken)
    {
        await using RoonResult<LuxHPA.RoonBroker.Api.Playlist> playlist = await session.Service<Playlists>().GetPlaylistAsync(playlistId, cancellationToken);
        await using RoonQuery<PlaylistItem> items = await Found(playlist, playlistRef).OpenItemsQueryAsync(
            this._profileId, new PlaylistItemQueryCriteria(), cancellationToken);
        return items.Items.ElementAtOrDefault(index)?.PlaylistItemId
               ?? throw LibraryLists.NoTrack(index);
    }

    /// <summary>
    /// Starts Roon Radio on the zone of a player from an item: a track, an album, an artist, a genre or a playlist
    /// </summary>
    /// <param name="session">The session of the connected Core</param>
    /// <param name="zone">The zone of the player</param>
    /// <param name="reference">The reference of the item</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes once the radio plays</returns>
    private async Task StartRadioAsync(RoonSession session, RoonOwnedZone zone, string reference, CancellationToken cancellationToken)
    {
        Library library = session.Service<Library>();
        string kind = reference.Split(':')[0];
        switch (kind)
        {
            case "track":
            {
                await using RoonResult<TrackLite> track = await library.GetTrackLiteAsync(IdOf(reference, kind), cancellationToken);
                await this.SwimAsync(zone, new SwimParameters
                {
                    BrokerId = session.BrokerId,
                    Priority = SwimPriority.Now,
                    Tracks = [Found(track, reference)],
                }, cancellationToken);
                break;
            }
            case "album":
            {
                await using RoonResult<AlbumLite> album = await library.GetAlbumLiteAsync(IdOf(reference, kind), cancellationToken);
                await this.SwimAsync(zone, new SwimParameters
                {
                    BrokerId = session.BrokerId,
                    Priority = SwimPriority.Now,
                    Albums = [Found(album, reference)],
                }, cancellationToken);
                break;
            }
            case "artist":
            {
                await using RoonResult<PerformerLite> artist = await library.GetPerformerLiteAsync(IdOf(reference, kind), cancellationToken);
                await this.SwimAsync(zone, new SwimParameters
                {
                    BrokerId = session.BrokerId,
                    Priority = SwimPriority.Now,
                    Performers = [Found(artist, reference)],
                }, cancellationToken);
                break;
            }
            case "genre":
                await this.SwimAsync(
                    zone, new SwimParameters { BrokerId = session.BrokerId, Priority = SwimPriority.Now, Genres = [ValueOf(reference, kind)] }, cancellationToken);
                break;
            case "playlist":
            {
                await using RoonResult<LuxHPA.RoonBroker.Api.Playlist> playlist = await session.Service<Playlists>().GetPlaylistAsync(
                    HexOf(reference, kind), cancellationToken);
                await this.SwimAsync(zone, new SwimParameters
                {
                    BrokerId = session.BrokerId,
                    Priority = SwimPriority.Now,
                    Playlists = [Found(playlist, reference)],
                }, cancellationToken);
                break;
            }
            default:
                throw new ControlException(ControlErrorKind.NotSupported, $"Roon does not start a radio from {reference}");
        }
    }

    /// <summary>
    /// Plays Roon Radio from <paramref name="seeds"/> on the zone of a player
    /// </summary>
    /// <param name="zone">The zone of the player</param>
    /// <param name="seeds">The items the radio starts from</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes once the radio plays</returns>
    private async Task SwimAsync(RoonOwnedZone zone, SwimParameters seeds, CancellationToken cancellationToken) =>
        await (await zone.PlaySwimAsync(this._profileId, seeds, cancellationToken)).DisposeAsync();

    /// <summary>
    /// A page of the artists that match <paramref name="criteria"/>
    /// </summary>
    /// <param name="criteria">The criteria</param>
    /// <param name="offset">The index of the first artist</param>
    /// <param name="count">Most artists returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    private Task<Page<Artist>> ArtistsAsync(PerformerQueryCriteria criteria, int offset, int count, CancellationToken cancellationToken) =>
        this.CallAsync(async (session, token) =>
        {
            await using RoonVirtualQuery<PerformerLite> query = await session.Service<Library>().OpenPerformerQueryAsync(
                this._profileId, criteria, QueryPageSize, token);
            return new Page<Artist>(offset, query.Count, await query.ReadAsync(Math.Max(0, offset), Math.Clamp(count, 0, MaxPage), ArtistOf, token));
        }, cancellationToken);

    /// <summary>
    /// A page of the albums that match <paramref name="criteria"/>
    /// </summary>
    /// <param name="criteria">The criteria</param>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    private Task<Page<Album>> AlbumsAsync(AlbumQueryCriteria criteria, int offset, int count, CancellationToken cancellationToken) =>
        this.CallAsync((session, token) => this.AlbumPageAsync(session, criteria, offset, count, token), cancellationToken);

    /// <summary>
    /// A page of the albums that match <paramref name="criteria"/>, read on <paramref name="session"/>
    /// </summary>
    /// <param name="session">The session of the connected Core</param>
    /// <param name="criteria">The criteria</param>
    /// <param name="offset">The index of the first album</param>
    /// <param name="count">Most albums returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    private async Task<Page<Album>> AlbumPageAsync(
        RoonSession session, AlbumQueryCriteria criteria, int offset, int count, CancellationToken cancellationToken)
    {
        await using RoonVirtualQuery<AlbumLite> query = await session.Service<Library>().OpenAlbumQueryAsync(
            this._profileId, criteria, QueryPageSize, cancellationToken);
        return new Page<Album>(
            offset, query.Count, await query.ReadAsync(Math.Max(0, offset), Math.Clamp(count, 0, MaxPage), AlbumOf, cancellationToken));
    }

    /// <summary>
    /// A page of the tracks that match <paramref name="criteria"/>
    /// </summary>
    /// <param name="criteria">The criteria</param>
    /// <param name="offset">The index of the first track</param>
    /// <param name="count">Most tracks returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    private Task<Page<Track>> TracksAsync(TrackQueryCriteria criteria, int offset, int count, CancellationToken cancellationToken) =>
        this.CallAsync(async (session, token) =>
        {
            await using RoonVirtualQuery<TrackLite> query = await session.Service<Library>().OpenTrackQueryAsync(
                this._profileId, criteria, QueryPageSize, token);
            return new Page<Track>(offset, query.Count, await query.ReadAsync(Math.Max(0, offset), Math.Clamp(count, 0, MaxPage), TrackOf, token));
        }, cancellationToken);

    /// <summary>
    /// A page of the genres in use, in the tree of the Core, whose name holds <paramref name="text"/>
    /// </summary>
    /// <param name="text">The text searched; <see langword="null"/> for all</param>
    /// <param name="offset">The index of the first genre</param>
    /// <param name="count">Most genres returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    private Task<Page<Genre>> GenresAsync(string? text, int offset, int count, CancellationToken cancellationToken) =>
        this.CallAsync(async (session, token) =>
        {
            await using RoonQuery<GenreLite> query = await session.Service<Library>().OpenGenreQueryAsync(
                this._profileId,
                new GenreQueryCriteria { RequireInUse = true, Ordering = new GenreQueryOrdering { Ordering = GenreOrdering.Name } },
                token);
            List<Genre> genres = new List<Genre>();

            foreach (GenreLite genre in query.Items)
            {
                if (genre.Name is string name && (text is null || name.Contains(text, StringComparison.CurrentCultureIgnoreCase)))
                    genres.Add(new Genre("genre:" + name, name, true));
            }

            return new Page<Genre>(offset, genres.Count, [.. Slice(genres, offset, count)]);
        }, cancellationToken);

    /// <summary>
    /// A page of the playlists whose name holds <paramref name="text"/>, by name
    /// </summary>
    /// <param name="text">The text searched; <see langword="null"/> for all</param>
    /// <param name="offset">The index of the first playlist</param>
    /// <param name="count">Most playlists returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    private Task<Page<Playlist>> PlaylistsAsync(string? text, int offset, int count, CancellationToken cancellationToken) =>
        this.CallAsync((session, _) =>
        {
            List<Playlist> playlists =
            [
                .. (session.Service<Playlists>().AllPlaylists ?? [])
                    .Select(PlaylistOf)
                    .Where(playlist => text is null || playlist.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
                    .OrderBy(playlist => playlist.Name, StringComparer.CurrentCultureIgnoreCase),
            ];
            return Task.FromResult(new Page<Playlist>(offset, playlists.Count, [.. Slice(playlists, offset, count)]));
        }, cancellationToken);

    /// <summary>
    /// A page of the stations of the internet radio
    /// </summary>
    /// <param name="offset">The index of the first station</param>
    /// <param name="count">Most stations returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    private Task<Page<CatalogItem>> StationsAsync(int offset, int count, CancellationToken cancellationToken) =>
        this.CallAsync(async (session, token) =>
        {
            await using RoonQuery<Channel> query = await session.Service<Radio>().OpenChannelQueryAsync(
                this._profileId, new ChannelQueryCriteria(), token);
            IReadOnlyList<Channel> stations = query.Items;
            return new Page<CatalogItem>(
                offset,
                stations.Count,
                [
                    .. Slice(stations, offset, count).Select(station => new CatalogItem(
                        "station:" + Convert.ToHexString(station.ChannelId ?? []),
                        CatalogKind.Station,
                        station.Name ?? "",
                        station.Description,
                        ImageKeyOf(station.Image),
                        true,
                        false)),
                ]);
        }, cancellationToken);

    #endregion
}
