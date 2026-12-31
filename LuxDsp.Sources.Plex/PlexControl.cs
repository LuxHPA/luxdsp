// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;
using Microsoft.Extensions.Logging;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Sources.Plex;

/// <summary>
/// The control of a Plex server: its library, and the queues LuxDSP keeps for the players. The events of the server
/// tell each step of a scan and leave out the ratings: its libraries are asked again and again, with the number each
/// raises when it changes.
/// </summary>
internal sealed class PlexControl : MusicServerControl
{
    #region Static fields

    /// <summary>
    /// What the server offers
    /// </summary>
    private static readonly ControlCapabilities s_capabilities = new ControlCapabilities(
        EditableQueue: true,
        ArtistImage: false,
        ZoneName: false,
        Sorts: new LibrarySorts(
            [LibrarySort.Name, LibrarySort.Added, LibrarySort.MostPlayed],
            [
                LibrarySort.Name,
                LibrarySort.Artist,
                LibrarySort.Year,
                LibrarySort.Added,
                LibrarySort.MostPlayed,
            ],
            [
                LibrarySort.Name,
                LibrarySort.Artist,
                LibrarySort.Album,
                LibrarySort.Year,
                LibrarySort.Added,
                LibrarySort.MostPlayed,
            ],
            [LibrarySort.Name],
            [LibrarySort.Name, LibrarySort.Added]),
        Indexes: new LibraryIndexes(true, true, true),
        Filters: LibraryFilters.All,
        ShufflePlay: true,
        // Only the tracks tell their format
        AlbumFormats: true,
        Waveforms: true,
        Services: false,
        Radio: false);

    #endregion

    #region Fields

    /// <summary>
    /// The settings of the server
    /// </summary>
    private readonly PlexServer _server;

    /// <summary>
    /// The interface of the server
    /// </summary>
    private readonly PlexClient _client;

    /// <summary>
    /// The library
    /// </summary>
    private readonly PlexLibrary _library;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts the control, which connects in the background
    /// </summary>
    /// <param name="settings">The settings of the server</param>
    /// <param name="plexTv">The addresses of <c>plex.tv</c></param>
    /// <param name="logger">The log of the control</param>
    public PlexControl(PlexSourceSettings settings, PlexTvAddresses plexTv, ILogger logger) : base("Plex", logger)
    {
        this._server = settings.Server;
        this._client = new PlexClient(settings.Server, settings.Login, plexTv, token => this.OnRenewed(
            settings with { Login = settings.Login with { ServerToken = token } }));
        this._library = new PlexLibrary(this._client, this.Calls, settings);
        this.Start();
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override Task<ControlImage> GetImageAsync(string key, int pixels, CancellationToken cancellationToken)
    {
        // The server would fetch an address of others too
        if (TextKey.TextOf(key) is not string path || !(path.StartsWith("/library/", StringComparison.Ordinal)
            || path.StartsWith("/playlists/", StringComparison.Ordinal)))
            throw new ControlException(ControlErrorKind.NotFound, $"unknown image {key}");

        return this.Calls.GetImageAsync(
            key,
            token => this._client.GetFileAsync(
                "photo/:/transcode",
                token,
                new Parameter("url", path),
                new Parameter("width", $"{pixels}"),
                new Parameter("height", $"{pixels}")),
            cancellationToken);
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override void Release() => this._client.Dispose();

    /// <inheritdoc/>
    protected override async Task<IReadOnlyList<QueueTrack>> GetQueueTracksAsync(
        string itemRef, CancellationToken cancellationToken) =>
        this.QueueTracksOf(await this._library.GetTracksAsync(LibraryKeys.ParsePlayed(itemRef), cancellationToken));

    /// <inheritdoc/>
    protected override async Task<IReadOnlyList<QueueTrack>> GetRadioTracksAsync(
        string itemRef, CancellationToken cancellationToken) =>
        this.QueueTracksOf(await this._library.GetStationAsync(itemRef, cancellationToken));

    /// <inheritdoc/>
    /// <remarks>A track with a rating below the top is no favorite, and keeps it</remarks>
    protected override async Task SetFavoriteAsync(
        string trackRef, bool favorite, CancellationToken cancellationToken)
    {
        string id = LibraryRef.Parse(trackRef, LibraryKeys.Track).Id;
        if (!favorite && !(await this._library.GetItemAsync(id, cancellationToken)).IsFavorite)
            return;

        await this.Calls.SendAsync(
            this._client,
            HttpMethod.Put,
            ":/rate",
            cancellationToken,
            new Parameter("identifier", "com.plexapp.plugins.library"),
            new Parameter("key", id),
            // Below zero the server takes the rating away
            new Parameter("rating", favorite ? $"{PlexLibrary.FavoriteRating}" : "-1"));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The server counts the play by itself, once enough of the track was heard
    /// </remarks>
    protected override async Task TellAsync(Listening listening, CancellationToken cancellationToken)
    {
        string id = PlexLibrary.TrackIdOf(listening.Track);
        await this.Calls.SendAsync(
            this._client,
            HttpMethod.Post,
            ":/timeline",
            cancellationToken,
            new Parameter("ratingKey", id),
            new Parameter("key", $"/library/metadata/{id}"),
            new Parameter("state", listening.Stage switch
            {
                ListeningStage.Paused => "paused",
                ListeningStage.Ended => "stopped",
                _ => "playing",
            }),
            new Parameter("time", $"{(long)(listening.Position * 1000)}"),
            new Parameter("duration", $"{(long)((listening.Track.Duration ?? 0) * 1000)}"),
            // Two players may hear the same track
            new Parameter("X-Plex-Session-Identifier", listening.PlayerId));
        // The server does not tell a rating given with another program
        if (listening.Stage != ListeningStage.Ended)
            await this.ReadFavoriteAsync(
                listening.Track.Ref,
                async () => (await this._library.GetItemAsync(id, cancellationToken)).IsFavorite);
    }

    /// <inheritdoc/>
    protected override async Task SessionAsync(CancellationToken cancellationToken)
    {
        PlexContainer identity = await this._client.GetIdentityAsync(cancellationToken);
        if (PlexClient.VersionProblem(identity) is string problem)
            throw new InvalidDataException(problem);
        if (identity.MachineIdentifier != this._server.Id)
            throw new InvalidDataException($"another server answers at {this._server.Address}");

        await this.PollAsync(
            async token => this._library.Take(await this._client.GetMusicLibrariesAsync(token)), cancellationToken);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Tracks of the library as those of a queue, whose files come as they are on the server
    /// </summary>
    /// <param name="tracks">The tracks</param>
    /// <returns>The tracks the server has a file of</returns>
    private IReadOnlyList<QueueTrack> QueueTracksOf(IReadOnlyList<PlexItem> tracks) =>
    [
        .. from track in tracks
           where track.File is not null
           select new QueueTrack(
               PlexLibrary.TrackOf(track),
               new HttpTrackFile(
                   this._client.Http,
                   () => this._client.Request(HttpMethod.Get, track.File!.Key.TrimStart('/')),
                   this._client.GetIdentityAsync),
               QueueTrack.FormatOf(Path.GetExtension(track.File!.Path)),
               track.IsFavorite),
    ];

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override ControlCapabilities Capabilities => s_capabilities;

    /// <inheritdoc/>
    protected override IServerLibrary Library => this._library;

    #endregion
}
