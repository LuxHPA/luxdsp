// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Control;
using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The control of LMS: the players of its server status, whether each plays as its status changes, the status of each
/// followed player over Cometd, commands, the library from its database queries and images over the web server, and
/// the volumes of the LuxDSP players with <c>mixer volume</c>.
/// </summary>
/// <remarks>
/// The three lines of a track are its title, artist and album; the position moves on from the <c>time</c> of the last
/// status while the player plays; the whole queue is read again when <c>playlist_timestamp</c> changes, and the time
/// left adds the tracks after the current one to what remains of it. The radio is on while Don't Stop The Music has a
/// source; turned off, LMS records the source <c>0</c>, so the last source seen on each player is saved and the radio
/// comes back on with it. Without a source in LMS the radio is off when one is saved, unavailable otherwise.
/// </remarks>
public sealed partial class LmsPlayerControl : IPlayerControl
{
    #region Static fields

    /// <summary>
    /// The longest wait for an answer of the web server to a request
    /// </summary>
    private static readonly TimeSpan s_requestTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// What LMS offers
    /// </summary>
    private static readonly ControlCapabilities s_capabilities = new ControlCapabilities(
        EditableQueue: true,
        ArtistImage: false,
        ZoneName: false,
        // Only the orders of the albums and the titles queries that sort the whole list: those by date added, play count
        // and last play stop at the "browseagelimit" of LMS, and the artists, the genres and the playlists take none
        Sorts: new LibrarySorts(
            [LibrarySort.Name],
            [LibrarySort.Name, LibrarySort.Artist, LibrarySort.Year],
            [LibrarySort.Name, LibrarySort.Album],
            [LibrarySort.Name],
            [LibrarySort.Name]),
        Indexes: new LibraryIndexes(true, true, true),
        Filters: LibraryFilters.All,
        ShufflePlay: true,
        // The albums query has no format: each album takes the one of its first track, read apart
        AlbumFormats: true,
        Waveforms: true,
        Services: true,
        Radio: true);

    #endregion

    #region Fields

    /// <summary>
    /// The connections to the web server, shared by both clients
    /// </summary>
    private readonly SocketsHttpHandler _handler = new SocketsHttpHandler();

    /// <summary>
    /// The client of the requests, with <see cref="s_requestTimeout"/>
    /// </summary>
    private readonly HttpClient _http;

    /// <summary>
    /// The client of the Cometd stream, without timeout
    /// </summary>
    private readonly HttpClient _streamHttp;

    /// <summary>
    /// The web server of LMS
    /// </summary>
    private readonly WebServer _server;

    /// <summary>
    /// The requests over the JSON-RPC interface
    /// </summary>
    private readonly LmsCalls _calls;

    /// <summary>
    /// The library
    /// </summary>
    private readonly LmsLibrary _library;

    /// <summary>
    /// The menus as catalogs
    /// </summary>
    private readonly LmsCatalog _catalog;

    /// <summary>
    /// The Cometd interface
    /// </summary>
    private readonly LmsCometdClient _cometd;

    /// <summary>
    /// The log of the control
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// The sources of Don't Stop The Music saved for the players
    /// </summary>
    private readonly ILmsRadioSources _radioSources;

    /// <summary>
    /// Stops the Cometd connection
    /// </summary>
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();

    /// <summary>
    /// The Cometd connection and the reading of its notifications
    /// </summary>
    private readonly Task _running;

    /// <summary>
    /// Serializes the access to <see cref="_followed"/>
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The followed players, by id
    /// </summary>
    private readonly Dictionary<string, LmsFollowedPlayer> _followed = new Dictionary<string, LmsFollowedPlayer>();

    /// <summary>
    /// Serializes the publication of <see cref="Players"/> and the access to <see cref="_musicServerPlayers"/>,
    /// <see cref="_playing"/> and <see cref="_luxDspPlayers"/>
    /// </summary>
    private readonly Lock _playersGate = new Lock();

    /// <summary>
    /// The players of the last server status
    /// </summary>
    private IReadOnlyList<LmsPlayer> _musicServerPlayers = Array.Empty<LmsPlayer>();

    /// <summary>
    /// Whether each player plays, by id: from the last server status, or from the status of the player when it came
    /// after it
    /// </summary>
    private readonly Dictionary<string, bool> _playing = new Dictionary<string, bool>(StringComparer.Ordinal);

    /// <summary>
    /// The LuxDSP players attached to the control, by the id LMS knows them by
    /// </summary>
    private readonly Dictionary<string, LuxDspPlayer> _luxDspPlayers = new Dictionary<string, LuxDspPlayer>(StringComparer.Ordinal);

    #endregion

    #region Constructor

    /// <summary>
    /// Starts following <paramref name="server"/>
    /// </summary>
    /// <param name="server">The web server of LMS</param>
    /// <param name="radioSources">The sources of Don't Stop The Music saved for the players</param>
    /// <param name="logger">The log of the control</param>
    public LmsPlayerControl(WebServer server, ILmsRadioSources radioSources, ILogger logger)
    {
        this._server = server;
        this._radioSources = radioSources;
        this._logger = logger;
        this._http = new HttpClient(this._handler, false) { Timeout = s_requestTimeout };
        this._streamHttp = new HttpClient(this._handler, false) { Timeout = Timeout.InfiniteTimeSpan };
        this._calls = new LmsCalls(new LmsRpcClient(server, this._http), this.State);
        this._library = new LmsLibrary(this._calls);
        this._catalog = new LmsCatalog(this._calls, this._library, logger);
        this._cometd = new LmsCometdClient(server, this._streamHttp, logger);
        this._running = Task.WhenAll(Task.Run(() => this._cometd.RunAsync(this._stop.Token)), Task.Run(this.ReadNotificationsAsync));
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public IDisposable Follow(string playerId)
    {
        lock (this._gate)
        {
            if (!this._followed.TryGetValue(playerId, out LmsFollowedPlayer? player))
            {
                player = new LmsFollowedPlayer(playerId);
                this._followed[playerId] = player;
                this._cometd.Follow(playerId, LmsRpcClient.StatusTags);
            }
            player.Handles++;
        }

        return new FollowHandle(this, playerId);
    }

    /// <inheritdoc/>
    public PlayerSnapshot? Snapshot(string playerId)
    {
        lock (this._gate)
        {
            return this._followed.TryGetValue(playerId, out LmsFollowedPlayer? player) ? player.Snapshot() : null;
        }
    }

    /// <inheritdoc/>
    public async Task<QueuePage> GetQueueAsync(string playerId, int offset, int count, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        lock (this._gate)
        {
            if (this._followed.TryGetValue(playerId, out LmsFollowedPlayer? player))
            {
                QueuePage? page = player.Queue(offset, count);
                if (page is not null)
                    return page;
            }
        }

        LmsPlayerStatus status = await this._calls.CallAsync(token => this._calls.Rpc.GetStatusAsync(playerId, offset, count, token), cancellationToken);
        List<QueueItem> items = (status.Playlist ?? Array.Empty<LmsTrack>()).Select(LmsFollowedPlayer.QueueItemOf).ToList();
        return new QueuePage(offset, status.PlaylistTracks ?? 0, LmsFollowedPlayer.QueueVersionOf(status), items);
    }

    /// <inheritdoc/>
    public async Task ExecuteAsync(string playerId, PlayerCommand command, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        LogCommand(this._logger, playerId, command);
        await this._calls.CallAsync(token => this.SendCommandAsync(playerId, command, token), cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<Artist>> GetArtistsAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        return this._library.GetArtistsAsync(offset, count, sort, filter, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>The orders are the <c>sort</c> of the albums query: album, artistalbum and yearalbum</remarks>
    public Task<Page<Album>> GetAlbumsAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        return this._library.GetAlbumsAsync(offset, count, sort, filter, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>The orders are the <c>sort</c> of the titles query: title and albumtrack</remarks>
    public Task<Page<Track>> GetTracksAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        return this._library.GetTracksAsync(offset, count, sort, filter, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<Genre>> GetGenresAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        return this._library.GetGenresAsync(offset, count, sort, filter, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetArtistIndexAsync(LibrarySort? sort, CancellationToken cancellationToken)
    {
        return this._library.GetArtistIndexAsync(sort, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// LMS indexes the albums by the first key of their order: the title, the artist, or the year, which has no letters
    /// </remarks>
    public Task<IReadOnlyList<IndexLetter>> GetAlbumIndexAsync(LibrarySort? sort, CancellationToken cancellationToken)
    {
        return this._library.GetAlbumIndexAsync(sort, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetGenreIndexAsync(LibrarySort? sort, CancellationToken cancellationToken)
    {
        return this._library.GetGenreIndexAsync(sort, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<Playlist>> GetPlaylistsAsync(int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken)
    {
        return this._library.GetPlaylistsAsync(offset, count, sort, filter, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<Artist>> SearchArtistsAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        return this._catalog.SearchArtistsAsync(playerId, text, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>A match of an online service has its name, with the line under it in place of the artist</remarks>
    public Task<Page<Album>> SearchAlbumsAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        return this._catalog.SearchAlbumsAsync(playerId, text, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>A match of an online service has its name, with the line under it in place of the artist</remarks>
    public Task<Page<Track>> SearchTracksAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        return this._catalog.SearchTracksAsync(playerId, text, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<Playlist>> SearchPlaylistsAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        return this._catalog.SearchPlaylistsAsync(playerId, text, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>The online services give no genres among their matches: only those of the library match</remarks>
    public Task<Page<Genre>> SearchGenresAsync(string playerId, string text, int offset, int count, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        return this._library.GenresAsync(new string[] { $"search:{text}" }, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<Album>> GetNewMusicAsync(int offset, int count, CancellationToken cancellationToken)
    {
        return this._library.AlbumsAsync(new string[] { "sort:new" }, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<Album>> GetRecentlyPlayedAsync(int offset, int count, CancellationToken cancellationToken)
    {
        return this._library.AlbumsAsync(new string[] { "sort:recentlyplayed" }, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Page<CatalogItem>> GetFavoritesAsync(string playerId, int offset, int count, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        return this._catalog.GetFavoritesAsync(playerId, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The favorites of the top level that stand for an album of the library, in the order of the favorites: LMS keeps
    /// its favorites as one list of any kind, so the whole top level is read and its albums are paged here
    /// </remarks>
    public async Task<Page<Album>> GetFavoriteAlbumsAsync(string playerId, int offset, int count, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        return await this._catalog.GetFavoriteAlbumsAsync(playerId, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<CatalogFolder> GetFolderAsync(string playerId, string folderRef, int offset, int count, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        return await this._catalog.GetFolderAsync(playerId, folderRef, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<Page<Service>> GetServicesAsync(string playerId, int offset, int count, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        return await this._catalog.GetServicesAsync(offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<CatalogDetail> GetServiceAsync(string playerId, string serviceRef, int offset, int count, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        return await this._catalog.GetServiceAsync(playerId, serviceRef, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<CatalogDetail> GetRadioAsync(string playerId, int offset, int count, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        return await this._catalog.GetRadioAsync(offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<ArtistDetail> GetArtistAsync(string artistRef, int offset, int count, CancellationToken cancellationToken)
    {
        return this._library.GetArtistAsync(artistRef, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<AlbumDetail> GetAlbumAsync(string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        return this._library.GetAlbumAsync(albumRef, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<ArtistDetail> GetArtistAlbumsAsync(string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        return this._library.GetArtistAlbumsAsync(albumRef, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>LMS tells no similar albums: the page is empty</remarks>
    public Task<Page<Album>> GetSimilarAlbumsAsync(string albumRef, int offset, int count, CancellationToken cancellationToken)
    {
        LmsLibraryRef.Parse(albumRef, LmsLibraryRef.Album);
        return Task.FromResult(new Page<Album>(offset, 0, Array.Empty<Album>()));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The year comes with the album; the rest is gathered from all its tracks. Their format is the album's when they
    /// share codec, sample rate and bits, mixed otherwise; the album was added when its first track was; the folder is the
    /// one that holds the files of the tracks, which only local files have.
    /// </remarks>
    public Task<AlbumInfo> GetAlbumInfoAsync(string albumRef, CancellationToken cancellationToken)
    {
        return this._library.GetAlbumInfoAsync(albumRef, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<GenreDetail> GetGenreAsync(string genreRef, int offset, int count, CancellationToken cancellationToken)
    {
        return this._library.GetGenreAsync(genreRef, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>The format of an album is the one of its first track, read once until the library changes</remarks>
    public Task<IReadOnlyList<AlbumFormat>> GetAlbumFormatsAsync(IReadOnlyList<string> albumRefs, CancellationToken cancellationToken)
    {
        return this._library.GetAlbumFormatsAsync(albumRefs, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>The tracks of a playlist carry its name, so one query reads both</remarks>
    public Task<PlaylistDetail> GetPlaylistAsync(string playlistRef, int offset, int count, CancellationToken cancellationToken)
    {
        return this._library.GetPlaylistAsync(playlistRef, offset, count, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <c>playlistcontrol</c> loads, inserts or adds the tracks the reference selects; an album or a playlist loaded
    /// from one of its tracks starts at it with <c>play_index</c>. An item of a menu plays through its menu. An artist,
    /// an album, a genre or a playlist plays shuffled with the shuffle of the player turned on before it loads, so LMS
    /// shuffles it from its first track; the shuffle stays on.
    /// </remarks>
    public async Task<PlayResult> PlayAsync(string playerId, ItemPlay play, CancellationToken cancellationToken)
    {
        this.KnownPlayer(playerId);
        LmsPlaylistControl command = play.Action switch
        {
            ItemAction.PlayNow or ItemAction.PlayShuffled => LmsPlaylistControl.Load,
            ItemAction.PlayNext => LmsPlaylistControl.Insert,
            ItemAction.AddToQueue => LmsPlaylistControl.Add,
            _ => throw new ControlException(ControlErrorKind.NotSupported, $"LMS does not take {play.Action}"),
        };
        PlayResult outcome = new PlayResult(command == LmsPlaylistControl.Load ? ActionOutcome.NowPlaying : ActionOutcome.None);

        if (LmsMenuRef.TryParse(play.Ref, out LmsMenuRef parsed)
            && parsed.Menu != LmsLibraryRef.Artist
            && parsed.Menu != LmsLibraryRef.Album
            && parsed.Menu != LmsLibraryRef.Track
            && parsed.Menu != LmsLibraryRef.Genre
            && parsed.Menu != LmsLibraryRef.Playlist)
        {
            if (play.Action == ItemAction.PlayShuffled)
                throw new ControlException(ControlErrorKind.NotSupported, $"LMS does not shuffle {play.Ref}");
            if (play.From.HasValue && command != LmsPlaylistControl.Load)
                throw new ControlException(ControlErrorKind.NotSupported, "only playing now starts from an item of a folder");

            LmsMenuRef menuItem = (await this._catalog.MenuRefAsync(play.Ref, cancellationToken)).Ref;

            // The item of a folder that the playing starts from has the id of the folder followed by its index
            string itemId;
            if (play.From.HasValue)
            {
                string index = play.From.Value.ToString(CultureInfo.InvariantCulture);
                itemId = menuItem.ItemId is null ? index : $"{menuItem.ItemId}.{index}";
            }
            else
            {
                itemId = menuItem.ItemId ?? throw new ControlException(ControlErrorKind.NotSupported, $"the top of {menuItem.Menu} does not play");
            }
            await this._calls.CallAsync(token => this._calls.Rpc.PlayMenuItemAsync(playerId, menuItem.Menu, command, itemId, play.From.HasValue, token), cancellationToken);
            return outcome;
        }

        // An item of the library plays through playlistcontrol
        LmsLibraryRef item = LmsLibraryRef.Parse(
            play.Ref, LmsLibraryRef.Artist, LmsLibraryRef.Album, LmsLibraryRef.Track, LmsLibraryRef.Genre, LmsLibraryRef.Playlist);
        if (play.Action == ItemAction.PlayShuffled)
        {
            if (item.Key == LmsLibraryRef.Track || play.From.HasValue)
                throw new ControlException(ControlErrorKind.NotSupported, $"LMS does not shuffle {play.Ref}");

            await this._calls.CallAsync(token => this._calls.Rpc.SetShuffleAsync(playerId, LmsShuffle.Songs, token), cancellationToken);
        }
        List<KeyValuePair<string, string>> selection = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(item.Key, item.Id) };
        if (play.From.HasValue)
        {
            if (command != LmsPlaylistControl.Load || (item.Key != LmsLibraryRef.Album && item.Key != LmsLibraryRef.Playlist))
                throw new ControlException(ControlErrorKind.NotSupported, "only an album or a playlist plays from one of its tracks");
            selection.Add(new KeyValuePair<string, string>("play_index", play.From.Value.ToString(CultureInfo.InvariantCulture)));
        }
        await this._calls.CallAsync(token => this._calls.Rpc.PlaylistControlAsync(playerId, command, selection, token), cancellationToken);
        return outcome;
    }

    /// <inheritdoc/>
    /// <remarks>LMS answers a name already taken with the playlist that has it, which stays as it is</remarks>
    public Task<Playlist> CreatePlaylistAsync(string name, CancellationToken cancellationToken)
    {
        return this._library.CreatePlaylistAsync(name, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The tracks added are those of the library: one <c>playlists edit cmd:add</c> each, which LMS skips for a track the
    /// playlist already has
    /// </remarks>
    public Task EditPlaylistAsync(PlaylistEdit edit, CancellationToken cancellationToken)
    {
        return this._library.EditPlaylistAsync(edit, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<ControlImage> GetImageAsync(string key, int pixels, CancellationToken cancellationToken)
    {
        string path = LmsImageKey.ServerPath(key, pixels)
            ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown image {key}");
        return this._calls.CallAsync(
            async token =>
            {
                using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, this._server.Endpoint(path));
                request.Headers.Authorization = this._server.Authorization();
                using HttpResponseMessage response = await this._http.SendAsync(request, token);
                if (response.StatusCode == HttpStatusCode.NotFound)
                    throw new ControlException(ControlErrorKind.NotFound, $"LMS has no image {key}");

                response.EnsureSuccessStatusCode();
                string? type = response.Content.Headers.ContentType?.MediaType;
                byte[] content = await response.Content.ReadAsByteArrayAsync(token);
                return new ControlImage(content, type is not null && type.StartsWith("image/", StringComparison.Ordinal) ? type : "image/jpeg");
            },
            cancellationToken);
    }

    /// <inheritdoc/>
    public IPlayerLink Attach(PlayerIdentity player)
    {
        string mac = player.Mac.ToString();
        LuxDspPlayer attached;
        lock (this._playersGate)
        {
            if (!this._luxDspPlayers.TryGetValue(mac, out LuxDspPlayer? known) || known.Id != player.Id)
            {
                known = new LuxDspPlayer(player.Id);
                this._luxDspPlayers[mac] = known;
                this.PublishPlayers();
            }

            attached = known;
            attached.Links++;
        }

        return new LmsPlayerLink(this._calls.Rpc, player, () => this.Detach(mac, attached), this._logger);
    }

    /// <summary>
    /// Stops following LMS
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await this._stop.CancelAsync();
        await this._running;
        this._http.Dispose();
        this._streamHttp.Dispose();
        this._handler.Dispose();
        this._stop.Dispose();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Sends <paramref name="command"/> to <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="command">The command</param>
    /// <param name="cancellationToken">Stops the requests</param>
    private async Task SendCommandAsync(string playerId, PlayerCommand command, CancellationToken cancellationToken)
    {
        LmsRpcClient rpc = this._calls.Rpc;
        switch (command)
        {
            case PlayerCommand.Play:
                await rpc.PlayAsync(playerId, cancellationToken);
                break;
            case PlayerCommand.Pause:
                await rpc.PauseAsync(playerId, true, cancellationToken);
                break;
            case PlayerCommand.Stop:
                await rpc.StopAsync(playerId, cancellationToken);
                break;
            case PlayerCommand.Next:
                await rpc.NextAsync(playerId, cancellationToken);
                break;
            case PlayerCommand.Previous:
                await rpc.PreviousAsync(playerId, cancellationToken);
                break;
            case PlayerCommand.Seek seek:
                await rpc.SeekAsync(playerId, Math.Max(0, seek.Seconds), cancellationToken);
                break;
            case PlayerCommand.SetShuffle shuffle:
                await rpc.SetShuffleAsync(playerId, shuffle.On ? LmsShuffle.Songs : LmsShuffle.Off, cancellationToken);
                break;
            case PlayerCommand.SetRepeat repeat:
                LmsRepeat lmsRepeat = repeat.Mode switch
                {
                    RepeatMode.One => LmsRepeat.Song,
                    RepeatMode.All => LmsRepeat.All,
                    _ => LmsRepeat.Off,
                };
                await rpc.SetRepeatAsync(playerId, lmsRepeat, cancellationToken);
                break;
            case PlayerCommand.SetVolume volume:
                await rpc.SetVolumeAsync(playerId, LmsVolume.SqueezePlay.VolumeOf(volume.Value), cancellationToken);
                break;
            case PlayerCommand.StepVolume step:
                await rpc.ChangeVolumeAsync(playerId, step.Steps, cancellationToken);
                break;
            case PlayerCommand.SetMute mute:
                await rpc.SetMutingAsync(playerId, mute.Muted, cancellationToken);
                break;
            case PlayerCommand.PlayFromQueue from:
                if (!int.TryParse(from.ItemId, NumberStyles.None, CultureInfo.InvariantCulture, out int queueIndex))
                    throw new ControlException(ControlErrorKind.NotFound, $"unknown queue item {from.ItemId}");
                await rpc.PlayIndexAsync(playerId, queueIndex, cancellationToken);
                break;
            case PlayerCommand.MoveInQueue move:
                await rpc.MoveInQueueAsync(playerId, move.From, move.To, cancellationToken);
                break;
            case PlayerCommand.RemoveFromQueue remove:
                await rpc.DeleteFromQueueAsync(playerId, remove.Index, cancellationToken);
                break;
            case PlayerCommand.ClearQueue:
                // LMS deletes one track at a time: from the last one back, the tracks after the current one and then the
                // ones before it, the indexes still to delete stay valid
                LmsPlayerStatus queue = await rpc.GetStatusAsync(playerId, null, 1, cancellationToken);
                int tracks = queue.PlaylistTracks ?? 0;
                if (queue.PlaylistCurrentIndex is null && tracks > 0)
                {
                    await rpc.ClearQueueAsync(playerId, cancellationToken);
                    break;
                }
                for (int index = tracks - 1; index > queue.PlaylistCurrentIndex; index--)
                {
                    // The track right after the current one stays if the current track moved on to it meanwhile
                    if (index == queue.PlaylistCurrentIndex + 1
                        && (await rpc.GetStatusAsync(playerId, null, 1, cancellationToken)).PlaylistCurrentIndex != queue.PlaylistCurrentIndex)
                        break;
                    await rpc.DeleteFromQueueAsync(playerId, index, cancellationToken);
                }
                for (int index = (queue.PlaylistCurrentIndex ?? 0) - 1; index >= 0; index--)
                    await rpc.DeleteFromQueueAsync(playerId, index, cancellationToken);
                break;
            case PlayerCommand.SaveQueue save:
                await rpc.SaveQueueAsync(playerId, save.Name, cancellationToken);
                break;
            case PlayerCommand.AddFavorite:
                LmsPlayerStatus current = await rpc.GetStatusAsync(playerId, null, 1, cancellationToken);
                if ((current.PlaylistTracks ?? 0) <= 0 || current.Playlist is null || current.Playlist.Count == 0)
                    throw new ControlException(ControlErrorKind.NotFound, "the player has no current track");
                LmsTrack track = current.Playlist[0];
                if (track.Url is null)
                    throw new ControlException(ControlErrorKind.NotSupported, "the current track has no address");
                await rpc.AddFavoriteAsync(track.Url, track.Title ?? track.Url, cancellationToken);
                await this.RefreshFavoriteAsync(playerId, cancellationToken);
                break;
            case PlayerCommand.RemoveFavorite:
                string? key;
                lock (this._gate)
                {
                    key = this._followed.GetValueOrDefault(playerId)?.TrackKey;
                }
                LmsFavoriteMatch? match = key is null ? null : await rpc.FindFavoriteAsync(key, cancellationToken);
                if (match is null || match.Exists != true || match.Index is null)
                    throw new ControlException(ControlErrorKind.NotFound, "the current track is not a favorite");
                await rpc.DeleteFavoriteAsync(match.Index, cancellationToken);
                await this.RefreshFavoriteAsync(playerId, cancellationToken);
                break;
            case PlayerCommand.SetRadio radio:
                await this.SetRadioAsync(playerId, radio.On, cancellationToken);
                break;
            default:
                throw new ControlException(ControlErrorKind.NotSupported, $"LMS does not take {command.GetType().Name}");
        }
    }

    /// <summary>
    /// Turns Don't Stop The Music of <paramref name="playerId"/> on with its source, or off: the source of LMS, saved
    /// when there is one, or else the saved one
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="on">Whether the radio turns on</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <exception cref="ControlException">
    /// The saved sources cannot be read or written: <see cref="ControlErrorKind.Unavailable"/>; the player has no source:
    /// <see cref="ControlErrorKind.NotSupported"/>
    /// </exception>
    private async Task SetRadioAsync(string playerId, bool on, CancellationToken cancellationToken)
    {
        string? provider = await this._calls.Rpc.GetDontStopTheMusicProviderAsync(playerId, cancellationToken);
        string? source;
        try
        {
            if (provider is not null)
                await this._radioSources.SaveAsync(playerId, provider, cancellationToken);
            source = provider ?? await this._radioSources.GetAsync(playerId, cancellationToken);
        }
        catch (DbException error)
        {
            throw new ControlException(ControlErrorKind.Unavailable, "LuxDSP cannot keep the source of Don't Stop The Music", error);
        }
        if (source is null)
            throw new ControlException(ControlErrorKind.NotSupported, "the player has no source of Don't Stop The Music in LMS");

        await this._calls.Rpc.SetDontStopTheMusicProviderAsync(playerId, on ? source : null, cancellationToken);
        lock (this._gate)
        {
            LmsFollowedPlayer? followed = this._followed.GetValueOrDefault(playerId);
            if (followed is not null)
            {
                followed.RadioProvider = on ? source : null;
                followed.RadioSource = source;
            }
        }
        this.PlayerChanged?.Invoke(playerId);
    }

    /// <summary>
    /// Takes the notifications of Cometd until the connection stops: the state of the connection, the players of the
    /// server status and whether they play, and the status, queue, radio source and favorite of the followed players
    /// </summary>
    private async Task ReadNotificationsAsync()
    {
        await foreach (LmsNotification notification in this._cometd.Notifications.ReadAllAsync())
        {
            try
            {
                switch (notification)
                {
                    case LmsConnectionChanged changed:
                        this.State.Publish(changed.State switch
                        {
                            LmsConnectionState.Connected => ControlState.Connected,
                            LmsConnectionState.CredentialsRejected => ControlState.CredentialsRejected,
                            _ => ControlState.Unreachable,
                        });
                        break;
                    case LmsServerStatusChanged serverStatus:
                        this._library.TakeServerStatus(serverStatus.Status);
                        lock (this._playersGate)
                        {
                            this._musicServerPlayers = serverStatus.Status.Players ?? Array.Empty<LmsPlayer>();
                            this._playing.Clear();
                            foreach (LmsPlayer player in this._musicServerPlayers)
                            {
                                if (player.PlayerId is not null)
                                    this._playing[player.PlayerId] = player.IsPlaying == true;
                            }
                            this.PublishPlayers();
                        }
                        break;
                    case LmsPlayerModeChanged mode:
                        lock (this._playersGate)
                        {
                            this._playing[mode.PlayerId] = mode.Mode == LmsPlayMode.Play;
                            this.PublishPlayers();
                        }
                        break;
                    case LmsPlayerStatusChanged status:
                        await this.TakePlayerStatusAsync(status.PlayerId, status.Status);
                        break;
                    case LmsFavoritesChanged:
                        string[] followedIds;
                        lock (this._gate)
                        {
                            followedIds = this._followed.Keys.ToArray();
                        }
                        foreach (string playerId in followedIds)
                        {
                            await this.RefreshFavoriteAsync(playerId, this._stop.Token);
                            this.PlayerChanged?.Invoke(playerId);
                        }
                        break;
                }
            }
            catch (Exception error)
            {
                if (!(error is ControlException || error is OperationCanceledException))
                    throw;
                this._logger.LogLimited(LogLevel.Warning, "LMS notification not taken", $"LMS notification not taken error={error.Message}");
            }
        }
    }

    /// <summary>
    /// Takes a status of <paramref name="playerId"/>: whether it plays and, for a followed player, the status, the
    /// whole queue read again when its version changed, the source of Don't Stop The Music and whether a new current
    /// track is a favorite
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="status">The status</param>
    private async Task TakePlayerStatusAsync(string playerId, LmsPlayerStatus status)
    {
        lock (this._playersGate)
        {
            this._playing[playerId] = status.Mode == LmsPlayMode.Play;
            this.PublishPlayers();
        }

        // The status of a player not followed stops at whether it plays
        string? queueVersion;
        bool trackChanged;
        lock (this._gate)
        {
            if (!this._followed.TryGetValue(playerId, out LmsFollowedPlayer? player))
                return;
            player.Take(status);
            queueVersion = player.QueueVersion == player.StatusQueueVersion ? null : player.StatusQueueVersion;
            trackChanged = player.FavoriteTrack != player.TrackKey;
        }
        this.PlayerChanged?.Invoke(playerId);

        // The whole queue, read again when its version changed
        if (queueVersion is not null)
        {
            int tracks = status.PlaylistTracks ?? 0;
            LmsPlayerStatus? whole = tracks > 0
                ? await this._calls.CallAsync(token => this._calls.Rpc.GetStatusAsync(playerId, 0, tracks, token), this._stop.Token)
                : null;
            List<QueueItem> queue = (whole?.Playlist ?? Array.Empty<LmsTrack>()).Select(LmsFollowedPlayer.QueueItemOf).ToList();
            lock (this._gate)
            {
                this._followed.GetValueOrDefault(playerId)?.TakeQueue(whole is null ? queueVersion : LmsFollowedPlayer.QueueVersionOf(whole), queue);
            }
        }

        // The source of Don't Stop The Music: the one of LMS, saved when it changes, or the saved one
        string? provider;
        try
        {
            provider = await this._calls.Rpc.GetDontStopTheMusicProviderAsync(playerId, this._stop.Token);
        }
        catch (Exception error)
        {
            if (!(error is HttpRequestException || error is IOException || error is InvalidDataException || error is JsonException
                || error is TaskCanceledException))
                throw;
            provider = null;
        }
        string? source;
        lock (this._gate)
        {
            source = this._followed.GetValueOrDefault(playerId)?.RadioSource;
        }
        try
        {
            if (provider is not null && provider != source)
                await this._radioSources.SaveAsync(playerId, provider, this._stop.Token);
            source = provider ?? source ?? await this._radioSources.GetAsync(playerId, this._stop.Token);
        }
        catch (DbException error)
        {
            LogRadioSourceFailed(this._logger, playerId, error.Message);
            source = provider ?? source;
        }
        lock (this._gate)
        {
            LmsFollowedPlayer? followed = this._followed.GetValueOrDefault(playerId);
            if (followed is not null)
            {
                followed.RadioProvider = provider;
                followed.RadioSource = source;
            }
        }

        if (trackChanged)
            await this.RefreshFavoriteAsync(playerId, this._stop.Token);
        this.PlayerChanged?.Invoke(playerId);
    }

    /// <summary>
    /// Publishes the players connected to LMS in its last status that are LuxDSP players, each with whether it plays
    /// and the LuxDSP player it is, when they differ from the published ones; called under
    /// <see cref="_playersGate"/>
    /// </summary>
    private void PublishPlayers()
    {
        List<PlayerEntry> players = new List<PlayerEntry>(this._musicServerPlayers.Count);
        foreach (LmsPlayer player in this._musicServerPlayers)
        {
            if (player.PlayerId is not null && player.Connected != false
                && this._luxDspPlayers.GetValueOrDefault(player.PlayerId) is LuxDspPlayer luxDsp)
            {
                players.Add(new PlayerEntry(
                    player.PlayerId,
                    player.Name ?? player.PlayerId,
                    this._playing.GetValueOrDefault(player.PlayerId),
                    luxDsp.Id));
            }
        }
        if (!players.SequenceEqual(this.Players.Current.Value))
            this.Players.Publish(players);
    }

    /// <summary>
    /// Closes a link of <paramref name="attached"/>: the last one closed detaches it, unless it was attached again since
    /// </summary>
    /// <param name="mac">The id LMS knows the player by</param>
    /// <param name="attached">The LuxDSP player the link was opened for</param>
    private void Detach(string mac, LuxDspPlayer attached)
    {
        lock (this._playersGate)
        {
            if (--attached.Links == 0 && this._luxDspPlayers.GetValueOrDefault(mac) == attached)
            {
                this._luxDspPlayers.Remove(mac);
                this.PublishPlayers();
            }
        }
    }

    /// <summary>
    /// Reads again whether the current track of a followed player is a favorite
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="cancellationToken">Stops the reading</param>
    private async Task RefreshFavoriteAsync(string playerId, CancellationToken cancellationToken)
    {
        string? key;
        lock (this._gate)
        {
            key = this._followed.GetValueOrDefault(playerId)?.TrackKey;
        }

        bool? favorite = null;
        if (key is not null)
        {
            LmsFavoriteMatch match = await this._calls.CallAsync(token => this._calls.Rpc.FindFavoriteAsync(key, token), cancellationToken);
            favorite = match.Exists == true;
        }
        lock (this._gate)
        {
            this._followed.GetValueOrDefault(playerId)?.TakeFavorite(key, favorite);
        }
    }

    /// <summary>
    /// Fails with <see cref="ControlErrorKind.NotFound"/> when LMS does not list <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    private void KnownPlayer(string playerId)
    {
        if (!this.Players.Current.Value.Any(player => player.Id == playerId))
            throw new ControlException(ControlErrorKind.NotFound, $"unknown player {playerId}");
    }

    /// <summary>
    /// Logs a command sent to LMS for a player
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The id of the player</param>
    /// <param name="command">The command</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "LMS command player_id={PlayerId} command={Command}")]
    private static partial void LogCommand(ILogger logger, string playerId, PlayerCommand command);

    /// <summary>
    /// Logs that the source of Don't Stop The Music of a player was not kept
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The id of the player</param>
    /// <param name="error">The message of the failure</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "radio source of the LMS player not kept player_id={PlayerId} error={Error}")]
    private static partial void LogRadioSourceFailed(ILogger logger, string playerId, string error);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public ControlCapabilities Capabilities => s_capabilities;

    /// <inheritdoc/>
    public Watch<ControlState> State { get; } = new Watch<ControlState>(ControlState.Unreachable);

    /// <inheritdoc/>
    public Watch<IReadOnlyList<PlayerEntry>> Players { get; } = new Watch<IReadOnlyList<PlayerEntry>>(Array.Empty<PlayerEntry>());

    #endregion

    #region Events

    /// <inheritdoc/>
    public event Action<string>? PlayerChanged;

    #endregion

    #region Nested classes

    /// <summary>
    /// A LuxDSP player attached to the control
    /// </summary>
    /// <param name="id">The LuxDSP id of the player</param>
    private sealed class LuxDspPlayer(string id)
    {
        /// <summary>
        /// The LuxDSP id of the player
        /// </summary>
        public string Id { get; } = id;

        /// <summary>
        /// The links of the player still open
        /// </summary>
        public int Links { get; set; }
    }

    /// <summary>
    /// A handle of <see cref="Follow"/>: the last one disposed stops following the player
    /// </summary>
    private sealed class FollowHandle : IDisposable
    {
        #region Fields

        /// <summary>
        /// The control that follows the player
        /// </summary>
        private readonly LmsPlayerControl _control;

        /// <summary>
        /// The id of the followed player
        /// </summary>
        private readonly string _playerId;

        /// <summary>
        /// Whether the handle was disposed, 1 once it was
        /// </summary>
        private int _disposed;

        #endregion

        #region Constructor

        /// <summary>
        /// Holds one following of <paramref name="playerId"/>
        /// </summary>
        /// <param name="control">The control that follows the player</param>
        /// <param name="playerId">The id of the player</param>
        public FollowHandle(LmsPlayerControl control, string playerId)
        {
            this._control = control;
            this._playerId = playerId;
        }

        #endregion

        #region Public methods

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref this._disposed, 1) == 1)
                return;

            lock (this._control._gate)
            {
                if (this._control._followed.TryGetValue(this._playerId, out LmsFollowedPlayer? player) && --player.Handles == 0)
                {
                    this._control._followed.Remove(this._playerId);
                    this._control._cometd.Unfollow(this._playerId);
                }
            }
        }

        #endregion
    }

    #endregion
}
