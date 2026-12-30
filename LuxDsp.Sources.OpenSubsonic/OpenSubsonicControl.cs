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
internal sealed class OpenSubsonicControl : MusicServerControl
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
    /// The interface of the server
    /// </summary>
    private readonly OpenSubsonicClient _client;

    /// <summary>
    /// The client of the internet stations, which are on other servers
    /// </summary>
    private readonly HttpClient _stations = ServerHttp.CreatePublic();

    /// <summary>
    /// The library
    /// </summary>
    private readonly OpenSubsonicLibrary _library;

    /// <summary>
    /// The start of the last listening of each player that counted as played
    /// </summary>
    private readonly Dictionary<string, DateTimeOffset> _played =
        new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

    #endregion

    #region Constructor

    /// <summary>
    /// Starts the control, which connects in the background
    /// </summary>
    /// <param name="settings">The settings of the server</param>
    /// <param name="logger">The log of the control</param>
    public OpenSubsonicControl(OpenSubsonicSourceSettings settings, ILogger logger) : base("OpenSubsonic", logger)
    {
        this._client = new OpenSubsonicClient(settings);
        this._library = new OpenSubsonicLibrary(
            this._client, this.Calls, [.. settings.MusicFolders.Select(folder => folder.Id)]);
        this.Start();
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override Task<ControlImage> GetImageAsync(string key, int pixels, CancellationToken cancellationToken)
    {
        string id = TextKey.TextOf(key) ?? throw new ControlException(
            ControlErrorKind.NotFound, $"unknown image {key}");
        return this.Calls.GetImageAsync(
            key,
            token => this._client.GetFileAsync(
                "getCoverArt", token, new Parameter("id", id), new Parameter("size", $"{pixels}")),
            cancellationToken);
    }

    /// <inheritdoc/>
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        this._client.Dispose();
        this._stations.Dispose();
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
    protected override Task SaveQueueAsync(
        string name, IReadOnlyList<Track> tracks, CancellationToken cancellationToken) =>
        tracks.Any(track => OpenSubsonicLibrary.SongIdOf(track) is not null)
            ? base.SaveQueueAsync(name, tracks, cancellationToken)
            : throw new ControlException(ControlErrorKind.NotSupported, "the queue has no songs for a playlist");

    /// <inheritdoc/>
    protected override async Task TellAsync(Listening listening, CancellationToken cancellationToken)
    {
        if (OpenSubsonicLibrary.SongIdOf(listening.Track) is not string id)
            return;

        if (listening.Stage == ListeningStage.Started)
        {
            await this._library.CallAsync(
                "scrobble", cancellationToken, new Parameter("id", id), new Parameter("submission", "false"));
            // Another client may have changed the favorite since the track entered the queue
            this.TakeFavorite(
                listening.Track.Ref, (await this._library.GetSongAsync(id, cancellationToken)).Starred is not null);
        }

        double enough = Math.Min(listening.Track.Duration / 2 ?? PlayedSeconds, PlayedSeconds);
        if (listening.Listened >= enough && this._played.GetValueOrDefault(listening.PlayerId) != listening.StartedAt)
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

    /// <summary>
    /// Asks the state of the server until a request fails
    /// </summary>
    /// <param name="cancellationToken">Ends the session</param>
    protected override async Task SessionAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            SubsonicResult result = await this._client.CallAsync("getScanStatus", cancellationToken);
            await this._library.TakeScanAsync(
                result.Response.ScanStatus ?? new SubsonicScanStatus(), cancellationToken);
            this.Connection.Connected();
            await Task.Delay(s_pollInterval, cancellationToken);
        }
    }

    #endregion

    #region Private methods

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

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override ControlCapabilities Capabilities => s_capabilities;

    /// <inheritdoc/>
    protected override IServerLibrary Library => this._library;

    #endregion
}
