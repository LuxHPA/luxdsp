// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Microsoft.Extensions.Logging;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// The control of a music server that gives a library and files: the connection, the queues LuxDSP keeps for the
/// players and the library, the same for every player. The control of each music server derives from it and adds its
/// interface.
/// </summary>
public abstract partial class MusicServerControl : QueueControl, IPlayerControl
{
    #region Static fields

    /// <summary>
    /// How often the state of a server that tells no changes is asked
    /// </summary>
    private static readonly TimeSpan s_pollInterval = TimeSpan.FromSeconds(10);

    #endregion

    #region Fields

    /// <summary>
    /// The name of the music server in the log
    /// </summary>
    private readonly string _server;

    /// <summary>
    /// The log of the control
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// Stops the control
    /// </summary>
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();

    /// <summary>
    /// The connection and the reports of what the players hear
    /// </summary>
    private Task _running = Task.CompletedTask;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the control, which connects once <see cref="Start"/> is called. Its credentials are those of the
    /// settings: once the server refuses them, the control connects again only with other settings
    /// </summary>
    /// <param name="server">The name of the music server in the log and in the messages</param>
    /// <param name="logger">The log of the control</param>
    protected MusicServerControl(string server, ILogger logger)
    {
        this._server = server;
        this._logger = logger;
        this.Calls = new ServerCalls(server, this.State);
        this.Connection = new ServerConnection(server, logger, this.State.Publish, endsWhenRefused: true);
    }

    #endregion

    #region Events

    /// <summary>
    /// Raised with the settings to start from the next time, when the music server renewed the access to it
    /// </summary>
    public event Action<MusicServerSettings>? Renewed;

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public Task<Page<Artist>> GetArtistsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        this.Library.GetArtistsAsync(offset, count, sort, filter, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> GetAlbumsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        this.Library.GetAlbumsAsync(offset, count, sort, filter, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Track>> GetTracksAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        this.Library.GetTracksAsync(offset, count, sort, filter, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Genre>> GetGenresAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        this.Library.GetGenresAsync(offset, count, sort, filter, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Playlist>> GetPlaylistsAsync(
        int offset, int count, LibrarySort? sort, string? filter, CancellationToken cancellationToken) =>
        this.Library.GetPlaylistsAsync(offset, count, sort, filter, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetArtistIndexAsync(
        LibrarySort? sort, CancellationToken cancellationToken) =>
        this.Library.GetArtistIndexAsync(sort, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetAlbumIndexAsync(
        LibrarySort? sort, CancellationToken cancellationToken) =>
        this.Library.GetAlbumIndexAsync(sort, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<IndexLetter>> GetGenreIndexAsync(
        LibrarySort? sort, CancellationToken cancellationToken) =>
        this.Library.GetGenreIndexAsync(sort, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> GetNewMusicAsync(int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetAlbumsAsync(offset, count, LibrarySort.Added, null, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> GetRecentlyPlayedAsync(int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetRecentlyPlayedAsync(offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> GetFavoriteAlbumsAsync(
        string playerId, int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetFavoriteAlbumsAsync(offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<CatalogItem>> GetFavoritesAsync(
        string playerId, int offset, int count, CancellationToken cancellationToken) =>
        Task.FromResult(Page<CatalogItem>.Of(CatalogItem.FavoriteFolders, offset, count));

    /// <inheritdoc/>
    /// <remarks>
    /// The folders are those of <see cref="CatalogItem.FavoriteFolders"/>, and an artist, whose folder holds its albums
    /// </remarks>
    public async Task<CatalogFolder> GetFolderAsync(
        string playerId, string folderRef, int offset, int count, CancellationToken cancellationToken)
    {
        switch (folderRef)
        {
            case "favorites:albums":
                Page<Album> albums = await this.Library.GetFavoriteAlbumsAsync(offset, count, cancellationToken);
                return new CatalogFolder(false, false, albums.Map(CatalogItem.Of));
            case "favorites:artists":
                Page<Artist> artists = await this.Library.GetFavoriteArtistsAsync(offset, count, cancellationToken);
                return new CatalogFolder(false, false, artists.Map(CatalogItem.Of));
            case "favorites:tracks":
                Page<Track> tracks = await this.Library.GetFavoriteTracksAsync(offset, count, cancellationToken);
                return new CatalogFolder(false, false, tracks.Map(CatalogItem.Of));
            default:
                ArtistDetail detail = await this.Library.GetArtistAsync(folderRef, offset, count, cancellationToken);
                return new CatalogFolder(true, true, detail.Albums.Map(CatalogItem.Of));
        }
    }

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
        this.Library.GetRadioAsync(offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<ArtistDetail> GetArtistAsync(
        string artistRef, int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetArtistAsync(artistRef, offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<AlbumDetail> GetAlbumAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetAlbumAsync(albumRef, offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<ArtistDetail> GetArtistAlbumsAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetArtistAlbumsAsync(albumRef, offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> GetSimilarAlbumsAsync(
        string albumRef, int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetSimilarAlbumsAsync(albumRef, offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<AlbumInfo> GetAlbumInfoAsync(string albumRef, CancellationToken cancellationToken) =>
        this.Library.GetAlbumInfoAsync(albumRef, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<AlbumFormat>> GetAlbumFormatsAsync(
        IReadOnlyList<string> albumRefs, CancellationToken cancellationToken) =>
        this.Library.GetAlbumFormatsAsync(albumRefs, cancellationToken);

    /// <inheritdoc/>
    public Task<GenreDetail> GetGenreAsync(
        string genreRef, int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetGenreAsync(genreRef, offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<PlaylistDetail> GetPlaylistAsync(
        string playlistRef, int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetPlaylistAsync(playlistRef, offset, count, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Artist>> SearchArtistsAsync(
        string playerId, string text, int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetArtistsAsync(offset, count, null, text, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Album>> SearchAlbumsAsync(
        string playerId, string text, int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetAlbumsAsync(offset, count, null, text, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Track>> SearchTracksAsync(
        string playerId, string text, int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetTracksAsync(offset, count, null, text, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Playlist>> SearchPlaylistsAsync(
        string playerId, string text, int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetPlaylistsAsync(offset, count, null, text, cancellationToken);

    /// <inheritdoc/>
    public Task<Page<Genre>> SearchGenresAsync(
        string playerId, string text, int offset, int count, CancellationToken cancellationToken) =>
        this.Library.GetGenresAsync(offset, count, null, text, cancellationToken);

    /// <inheritdoc/>
    public virtual Task CheckPlaylistNameAsync(
        string name, string? renamedRef, CancellationToken cancellationToken) =>
        LibraryLists.CheckFreeAsync(this, name, renamedRef, cancellationToken);

    /// <inheritdoc/>
    public Task<Playlist> CreatePlaylistAsync(string name, CancellationToken cancellationToken) =>
        this.Library.CreatePlaylistAsync(name, [], cancellationToken);

    /// <inheritdoc/>
    public Task EditPlaylistAsync(PlaylistEdit edit, CancellationToken cancellationToken) =>
        this.Library.EditPlaylistAsync(edit, cancellationToken);

    /// <inheritdoc/>
    public abstract Task<ControlImage> GetImageAsync(string key, int pixels, CancellationToken cancellationToken);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await this._stop.CancelAsync();
        try
        {
            await this._running;
        }
        finally
        {
            this._stop.Dispose();
            this.Release();
        }
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// Connects in the background and reports what the players hear, until the control is disposed. The derived control
    /// calls it once, at the end of its construction.
    /// </summary>
    protected void Start()
    {
        this._running = Task.WhenAll(
            Task.Run(() => this.Connection.RunAsync(this.SessionAsync, this._stop.Token)),
            Task.Run(() => this.ReportListeningAsync(this._stop.Token)));
    }

    /// <summary>
    /// Releases the clients of the music server, once nothing of the control runs any more
    /// </summary>
    protected abstract void Release();

    /// <summary>
    /// Runs a session, as in <see cref="ServerConnection.RunAsync"/>
    /// </summary>
    /// <param name="cancellationToken">Ends the session</param>
    protected abstract Task SessionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The session of a server that tells no changes: its state is asked until a request fails
    /// </summary>
    /// <param name="ask">Asks the state of the server and takes it</param>
    /// <param name="cancellationToken">Ends the session</param>
    protected async Task PollAsync(Func<CancellationToken, Task> ask, CancellationToken cancellationToken)
    {
        while (true)
        {
            await ask(cancellationToken);
            this.Connection.Connected();
            await Task.Delay(s_pollInterval, cancellationToken);
        }
    }

    /// <summary>
    /// Raises <see cref="Renewed"/>
    /// </summary>
    /// <param name="settings">The settings, with the renewed access</param>
    protected void OnRenewed(MusicServerSettings settings) => this.Renewed?.Invoke(settings);

    /// <summary>
    /// Tells the music server what a player hears, as <see cref="QueueControl.ReportAsync"/>
    /// </summary>
    /// <param name="listening">The stage of the listening</param>
    /// <param name="cancellationToken">Stops the requests</param>
    protected abstract Task TellAsync(Listening listening, CancellationToken cancellationToken);

    /// <inheritdoc/>
    /// <remarks>
    /// A listening that is not told, whatever the reason, goes in the log and leaves the others; a server that refuses
    /// the credentials is told none
    /// </remarks>
    protected sealed override async Task ReportAsync(Listening listening, CancellationToken cancellationToken)
    {
        if (this.State.Current.Value == ControlState.CredentialsRejected)
            return;

        try
        {
            await this.TellAsync(listening, cancellationToken);
        }
        catch (Exception error)
        {
            if (error is OperationCanceledException && cancellationToken.IsCancellationRequested)
                throw;

            LogNotReported(this._logger, this._server, listening.Track.Ref, error.Message);
        }
    }

    /// <inheritdoc/>
    /// <remarks>A favorite the server fails to give goes in the log, and the one shown stays</remarks>
    protected sealed override async Task ReadFavoriteAsync(string trackRef, Func<Task<bool>> read)
    {
        try
        {
            await base.ReadFavoriteAsync(trackRef, read);
        }
        catch (ControlException error)
        {
            LogFavoriteNotRead(this._logger, this._server, trackRef, error.Message);
        }
    }

    /// <inheritdoc/>
    protected override Task SaveQueueAsync(
        string name, IReadOnlyList<Track> tracks, CancellationToken cancellationToken) =>
        this.Library.CreatePlaylistAsync(name, tracks, cancellationToken);

    #endregion

    #region Private methods

    /// <summary>
    /// Logs a listening the server did not take
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="server">The name of the music server</param>
    /// <param name="track">The reference of the track</param>
    /// <param name="reason">Why</param>
    [LoggerMessage(
        Level = LogLevel.Warning, Message = "{Server} listening not reported track={Track} reason={Reason}")]
    private static partial void LogNotReported(ILogger logger, string server, string track, string reason);

    /// <summary>
    /// Logs a favorite the server did not give
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="server">The name of the music server</param>
    /// <param name="track">The reference of the track</param>
    /// <param name="reason">Why</param>
    [LoggerMessage(
        Level = LogLevel.Warning, Message = "{Server} favorite not read track={Track} reason={Reason}")]
    private static partial void LogFavoriteNotRead(ILogger logger, string server, string track, string reason);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public abstract ControlCapabilities Capabilities { get; }

    /// <inheritdoc/>
    public Watch<ControlState> State { get; } = new Watch<ControlState>(ControlState.Unreachable);

    /// <summary>
    /// The library
    /// </summary>
    protected abstract IServerLibrary Library { get; }

    /// <summary>
    /// Runs the requests with their failures as <see cref="ControlException"/>
    /// </summary>
    protected ServerCalls Calls { get; }

    /// <summary>
    /// Keeps the control connected
    /// </summary>
    protected ServerConnection Connection { get; }

    #endregion
}
