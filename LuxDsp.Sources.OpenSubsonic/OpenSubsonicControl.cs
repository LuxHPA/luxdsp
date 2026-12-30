// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;
using Microsoft.Extensions.Logging;
using System.Globalization;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Sources.OpenSubsonic;

/// <summary>
/// The control of an OpenSubsonic server: its library, and the queues LuxDSP keeps for the players. The server sends
/// nothing by itself: its state is asked every <see cref="s_pollInterval"/>, which also tells when the library changed.
/// </summary>
internal sealed partial class OpenSubsonicControl : QueueControl, IPlayerControl
{
    #region Constants

    /// <summary>
    /// The longest a track is listened to before it counts as played, in seconds. With half of the track it is the rule
    /// the server itself applies to what its own player reports: <c>ReportPlayback</c> in
    /// <c>core/scrobbler/play_tracker.go</c> of Navidrome.
    /// </summary>
    private const double PlayedSeconds = 240;

    #endregion

    #region Static fields

    /// <summary>
    /// How often the state of the server is asked
    /// </summary>
    private static readonly TimeSpan s_pollInterval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// What the server offers
    /// </summary>
    private static readonly ControlCapabilities s_capabilities = new ControlCapabilities(
        EditableQueue: true,
        ArtistImage: false,
        ZoneName: false,
        // The songs come in the order the server found them; the albums by number of plays are only those played
        Sorts: new LibrarySorts(
            [LibrarySort.Name],
            [LibrarySort.Name, LibrarySort.Artist, LibrarySort.Year, LibrarySort.Added],
            [],
            [LibrarySort.Name],
            [LibrarySort.Name]),
        Indexes: new LibraryIndexes(true, true, true),
        Filters: LibraryFilters.All,
        ShufflePlay: true,
        // Only the songs tell their format
        AlbumFormats: true,
        Waveforms: true,
        Services: false,
        Radio: true);

    #endregion

    #region Fields

    /// <summary>
    /// The log of the control
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// The interface of the server
    /// </summary>
    private readonly OpenSubsonicClient _client;

    /// <summary>
    /// The client of the internet stations, which are on other servers
    /// </summary>
    private readonly HttpClient _stations = ServerHttp.CreatePublic();

    /// <summary>
    /// Runs the requests with their failures as <see cref="ControlException"/>
    /// </summary>
    private readonly ServerCalls _calls;

    /// <summary>
    /// The library
    /// </summary>
    private readonly OpenSubsonicLibrary _library;

    /// <summary>
    /// Keeps the control connected
    /// </summary>
    private readonly ServerConnection _connection;

    /// <summary>
    /// The start of the last listening of each player that counted as played
    /// </summary>
    private readonly Dictionary<string, DateTimeOffset> _played =
        new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

    /// <summary>
    /// Stops the control
    /// </summary>
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();

    /// <summary>
    /// The connection and the reports of what the players hear
    /// </summary>
    private readonly Task _running;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts the control, which connects in the background
    /// </summary>
    /// <param name="settings">The settings of the server</param>
    /// <param name="logger">The log of the control</param>
    public OpenSubsonicControl(OpenSubsonicSourceSettings settings, ILogger logger)
    {
        this._logger = logger;
        this._client = new OpenSubsonicClient(settings);
        this._calls = new ServerCalls("OpenSubsonic", this.State);
        this._library = new OpenSubsonicLibrary(
            this._client, this._calls, [.. settings.MusicFolders.Select(folder => folder.Id)]);
        this._connection = new ServerConnection("OpenSubsonic", logger, this.State.Publish);
        this._running = Task.WhenAll(
            Task.Run(() => this._connection.RunAsync(this.SessionAsync, this._stop.Token)),
            Task.Run(() => this.ReportListeningAsync(this._stop.Token)));
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public Task<Page<Artist>> GetArtistsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        this._library.GetArtistsAsync(offset, count, filter, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> GetAlbumsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        this._library.GetAlbumsAsync(offset, count, sort, filter, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Track>> GetTracksAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        this._library.GetTracksAsync(offset, count, filter, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Genre>> GetGenresAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        this._library.GetGenresAsync(offset, count, filter, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetArtistIndexAsync(
        LibrarySort? sort, CancellationToken cancellationToken) =>
        this._library.GetArtistIndexAsync(cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetAlbumIndexAsync(
        LibrarySort? sort, CancellationToken cancellationToken) =>
        this._library.GetAlbumIndexAsync(sort, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetGenreIndexAsync(
        LibrarySort? sort, CancellationToken cancellationToken) =>
        this._library.GetGenreIndexAsync(cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Playlist>> GetPlaylistsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        this._library.GetPlaylistsAsync(offset, count, filter, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> GetNewMusicAsync(int offset, int count, CancellationToken cancellationToken) =>
        this._library.AlbumsAsync("newest", offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> GetRecentlyPlayedAsync(int offset, int count, CancellationToken cancellationToken) =>
        this._library.AlbumsAsync("recent", offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<CatalogItem>> GetFavoritesAsync(
        string playerId, int offset, int count, CancellationToken cancellationToken) =>
        Task.FromResult(Page<CatalogItem>.Of(CatalogItem.FavoriteFolders, offset, count));

    /// <inheritdoc/>
    public Task<Page<Album>> GetFavoriteAlbumsAsync(
        string playerId, int offset, int count, CancellationToken cancellationToken) =>
        this._library.AlbumsAsync("starred", offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<CatalogFolder> GetFolderAsync(
        string playerId, string folderRef, int offset, int count, CancellationToken cancellationToken) =>
        this._library.GetFolderAsync(folderRef, offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Service>> GetServicesAsync(
        string playerId, int offset, int count, CancellationToken cancellationToken) =>
        Task.FromResult(new Page<Service>(offset, 0, []));

    /// <inheritdoc/>
    public Task<CatalogDetail> GetServiceAsync(
        string playerId, string serviceRef, int offset, int count, CancellationToken cancellationToken) =>
        throw new ControlException(ControlErrorKind.NotFound, $"unknown service {serviceRef}");

    /// <inheritdoc/>
    public Task<CatalogDetail> GetRadioAsync(
        string playerId, int offset, int count, CancellationToken cancellationToken) =>
        this._library.GetRadioAsync(offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<ArtistDetail> GetArtistAsync(
        string artistRef, int offset, int count, CancellationToken cancellationToken) =>
        this._library.GetArtistAsync(artistRef, offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<AlbumDetail> GetAlbumAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken) =>
        this._library.GetAlbumAsync(albumRef, offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<ArtistDetail> GetArtistAlbumsAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken) =>
        this._library.GetArtistAlbumsAsync(albumRef, offset, count, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>The server knows no similar albums</remarks>
    public Task<Page<Album>> GetSimilarAlbumsAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken) =>
        Task.FromResult(new Page<Album>(offset, 0, []));

    /// <inheritdoc/>
    public Task<AlbumInfo> GetAlbumInfoAsync(string albumRef, CancellationToken cancellationToken) =>
        this._library.GetAlbumInfoAsync(albumRef, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<AlbumFormat>> GetAlbumFormatsAsync(
        IReadOnlyList<string> albumRefs, CancellationToken cancellationToken) =>
        this._library.GetAlbumFormatsAsync(albumRefs, cancellationToken);

    /// <inheritdoc/>
    public Task<GenreDetail> GetGenreAsync(
        string genreRef, int offset, int count, CancellationToken cancellationToken) =>
        this._library.GetGenreAsync(genreRef, offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<PlaylistDetail> GetPlaylistAsync(
        string playlistRef, int offset, int count, CancellationToken cancellationToken) =>
        this._library.GetPlaylistAsync(playlistRef, offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Artist>> SearchArtistsAsync(
        string playerId, string text, int offset, int count, CancellationToken cancellationToken) =>
        this._library.GetArtistsAsync(offset, count, text, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> SearchAlbumsAsync(
        string playerId, string text, int offset, int count, CancellationToken cancellationToken) =>
        this._library.GetAlbumsAsync(offset, count, null, text, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Track>> SearchTracksAsync(
        string playerId, string text, int offset, int count, CancellationToken cancellationToken) =>
        this._library.GetTracksAsync(offset, count, text, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Playlist>> SearchPlaylistsAsync(
        string playerId, string text, int offset, int count, CancellationToken cancellationToken) =>
        this._library.GetPlaylistsAsync(offset, count, text, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Genre>> SearchGenresAsync(
        string playerId, string text, int offset, int count, CancellationToken cancellationToken) =>
        this._library.GetGenresAsync(offset, count, text, cancellationToken);

    /// <inheritdoc/>
    public Task<Playlist> CreatePlaylistAsync(string name, CancellationToken cancellationToken) =>
        this._library.CreatePlaylistAsync(name, [], cancellationToken);

    /// <inheritdoc/>
    public Task EditPlaylistAsync(PlaylistEdit edit, CancellationToken cancellationToken) =>
        this._library.EditPlaylistAsync(edit, cancellationToken);

    /// <inheritdoc/>
    public Task<ControlImage> GetImageAsync(string key, int pixels, CancellationToken cancellationToken)
    {
        string id = TextKey.TextOf(key) ?? throw new ControlException(
            ControlErrorKind.NotFound, $"unknown image {key}");
        return this._calls.GetImageAsync(
            key,
            token => this._client.GetFileAsync(
                "getCoverArt", token, new Parameter("id", id), new Parameter("size", $"{pixels}")),
            cancellationToken);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await this._stop.CancelAsync();
        await this._running;
        this._client.Dispose();
        this._stations.Dispose();
        this._stop.Dispose();
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async Task<IReadOnlyList<QueueTrack>> GetQueueTracksAsync(
        string itemRef, CancellationToken cancellationToken)
    {
        LibraryRef item = LibraryRef.Parse(
            itemRef,
            OpenSubsonicLibrary.Track,
            OpenSubsonicLibrary.Album,
            OpenSubsonicLibrary.Artist,
            OpenSubsonicLibrary.Genre,
            OpenSubsonicLibrary.Playlist,
            OpenSubsonicLibrary.Station);
        if (item.Key != OpenSubsonicLibrary.Station)
            return [.. (await this._library.GetSongsAsync(item, cancellationToken)).Select(this.QueueTrackOf)];

        SubsonicStation station = await this._library.GetStationAsync(item, cancellationToken);
        if (!Uri.TryCreate(station.StreamUrl, UriKind.Absolute, out Uri? address) || !ServerHttp.IsHttp(address))
            throw new ControlException(ControlErrorKind.Failed, $"the station {item.Term} has no HTTP address");

        Track track = new Track(
            item.Term,
            station.Name ?? station.Id,
            null,
            null,
            null,
            null,
            null,
            OpenSubsonicLibrary.ImageKeyOf(station.CoverArt),
            false);
        HttpTrackFile stream = new HttpTrackFile(
            this._stations, cancellation => StationAddress.RequestAsync(this._stations, address, cancellation));
        return [new QueueTrack(track, stream, SourceFormat.Encoded)];
    }

    /// <inheritdoc/>
    protected override Task SetFavoriteAsync(string trackRef, bool favorite, CancellationToken cancellationToken) =>
        this._library.CallAsync(
            favorite ? "star" : "unstar",
            cancellationToken,
            new Parameter("id", LibraryRef.Parse(trackRef, OpenSubsonicLibrary.Track).Id));

    /// <inheritdoc/>
    /// <remarks>
    /// A playlist holds only songs: the stations are left out, and a queue without songs is not saved, with
    /// <see cref="ControlErrorKind.NotSupported"/>
    /// </remarks>
    protected override async Task SaveQueueAsync(
        string name, IReadOnlyList<Track> tracks, CancellationToken cancellationToken)
    {
        List<string> songs = [.. tracks.Select(SongIdOf).OfType<string>()];
        if (songs.Count == 0)
            throw new ControlException(ControlErrorKind.NotSupported, "the queue has no songs for a playlist");

        await this._library.CreatePlaylistAsync(name, songs, cancellationToken);
    }

    /// <inheritdoc/>
    protected override async Task ReportAsync(Listening listening, CancellationToken cancellationToken)
    {
        if (SongIdOf(listening.Track) is not string id)
            return;

        try
        {
            if (listening.Stage == ListeningStage.Started)
            {
                await this._library.CallAsync(
                    "scrobble", cancellationToken, new Parameter("id", id), new Parameter("submission", "false"));
                // Another client may have changed the favorite since the track entered the queue
                this.TakeFavorite(
                    listening.Track.Ref, (await this._library.GetSongAsync(id, cancellationToken)).Starred is not null);
            }

            double enough = Math.Min(listening.Track.Duration / 2 ?? PlayedSeconds, PlayedSeconds);
            if (listening.Listened >= enough
                && this._played.GetValueOrDefault(listening.PlayerId) != listening.StartedAt)
            {
                this._played[listening.PlayerId] = listening.StartedAt;
                await this._library.CallAsync(
                    "scrobble",
                    cancellationToken,
                    new Parameter("id", id),
                    new Parameter(
                        "time", listening.StartedAt.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)),
                    new Parameter("submission", "true"));
            }
        }
        catch (ControlException error)
        {
            LogNotReported(this._logger, listening.Track.Ref, error.Message);
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Logs a listening the server did not take
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="track">The reference of the track</param>
    /// <param name="reason">Why</param>
    [LoggerMessage(
        Level = LogLevel.Warning, Message = "OpenSubsonic listening not reported track={Track} reason={Reason}")]
    private static partial void LogNotReported(ILogger logger, string track, string reason);

    /// <summary>
    /// Asks the state of the server until a request fails
    /// </summary>
    /// <param name="cancellationToken">Ends the session</param>
    private async Task SessionAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            SubsonicResult result = await this._client.CallAsync("getScanStatus", cancellationToken);
            await this._library.TakeScanAsync(
                result.Response.ScanStatus ?? new SubsonicScanStatus(), cancellationToken);
            this._connection.Connected();
            await Task.Delay(s_pollInterval, cancellationToken);
        }
    }

    /// <summary>
    /// A song as a track of the queue, whose file comes as it is on the server
    /// </summary>
    /// <param name="song">The song</param>
    /// <returns>The track</returns>
    private QueueTrack QueueTrackOf(SubsonicSong song)
    {
        bool dsd = song.Suffix is "dsf" or "dff";
        return new QueueTrack(
            OpenSubsonicLibrary.TrackOf(song),
            new HttpTrackFile(
                this._client.Http,
                () => this._client.Request("stream", new Parameter("id", song.Id), new Parameter("format", "raw"))),
            dsd ? SourceFormat.Dsd : SourceFormat.Encoded,
            song.Starred is not null);
    }

    /// <summary>
    /// The id of a track of the queue on the server
    /// </summary>
    /// <param name="track">The track</param>
    /// <returns>The id; <see langword="null"/> for a station</returns>
    private static string? SongIdOf(Track track)
    {
        LibraryRef item = LibraryRef.Parse(track.Ref, OpenSubsonicLibrary.Track, OpenSubsonicLibrary.Station);
        return item.Key == OpenSubsonicLibrary.Track ? item.Id : null;
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public ControlCapabilities Capabilities => s_capabilities;

    /// <inheritdoc/>
    public Watch<ControlState> State { get; } = new Watch<ControlState>(ControlState.Unreachable);

    #endregion
}
