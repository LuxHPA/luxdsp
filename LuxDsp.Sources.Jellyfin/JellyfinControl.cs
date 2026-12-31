// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;
using Microsoft.Extensions.Logging;
using System.Net.WebSockets;
using System.Text.Json;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Sources.Jellyfin;

/// <summary>
/// The control of a Jellyfin server: its library, and the queues LuxDSP keeps for the players. The server tells on a
/// web socket when the library changes and when the user adds a favorite, with any program.
/// </summary>
internal sealed class JellyfinControl : MusicServerControl
{
    #region Constants

    /// <summary>
    /// The largest message of the server, in bytes: the changes of a large library name all their items
    /// </summary>
    private const int MaxMessage = 16 * 1024 * 1024;

    #endregion

    #region Static fields

    /// <summary>
    /// How often the server is told that the web socket is alive, which it closes after a minute, and is asked whether
    /// the token is still valid, which it does not tell on the socket
    /// </summary>
    private static readonly TimeSpan s_checkInterval = TimeSpan.FromSeconds(20);

    /// <summary>
    /// What the server offers
    /// </summary>
    private static readonly ControlCapabilities s_capabilities = new ControlCapabilities(
        EditableQueue: true,
        ArtistImage: false,
        ZoneName: false,
        // The server counts the plays of the tracks alone
        Sorts: new LibrarySorts(
            [LibrarySort.Name, LibrarySort.Added],
            [LibrarySort.Name, LibrarySort.Artist, LibrarySort.Year, LibrarySort.Added],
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
    /// The interface of the server
    /// </summary>
    private readonly JellyfinClient _client;

    /// <summary>
    /// The library
    /// </summary>
    private readonly JellyfinLibrary _library;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts the control, which connects in the background
    /// </summary>
    /// <param name="settings">The settings of the server</param>
    /// <param name="logger">The log of the control</param>
    public JellyfinControl(JellyfinSourceSettings settings, ILogger logger) : base("Jellyfin", logger)
    {
        this._client = new JellyfinClient(settings.Server, settings.Login.Token);
        this._library = new JellyfinLibrary(this._client, this.Calls, settings);
        this.Start();
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override Task CheckPlaylistNameAsync(
        string name, string? renamedRef, CancellationToken cancellationToken) =>
        this._library.CheckPlaylistNameAsync(name, renamedRef, cancellationToken);

    /// <inheritdoc/>
    public override Task<ControlImage> GetImageAsync(string key, int pixels, CancellationToken cancellationToken)
    {
        string[] image = TextKey.TextOf(key)?.Split('/') ?? [];
        if (image.Length != 2 || !Guid.TryParseExact(image[0], "N", out _))
            throw new ControlException(ControlErrorKind.NotFound, $"unknown image {key}");

        return this.Calls.GetImageAsync(
            key,
            token => this._client.GetFileAsync(
                $"Items/{image[0]}/Images/Primary",
                token,
                new Parameter("tag", image[1]),
                new Parameter("maxWidth", $"{pixels}"),
                new Parameter("maxHeight", $"{pixels}")),
            cancellationToken);
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override void Release() => this._client.Dispose();

    /// <inheritdoc/>
    protected override async Task<IReadOnlyList<QueueTrack>> GetQueueTracksAsync(
        string itemRef, CancellationToken cancellationToken)
    {
        LibraryRef item = LibraryKeys.ParsePlayed(itemRef);
        return [.. (await this._library.GetTracksAsync(item, cancellationToken)).Select(this.QueueTrackOf)];
    }

    /// <inheritdoc/>
    protected override async Task<IReadOnlyList<QueueTrack>> GetRadioTracksAsync(
        string itemRef, CancellationToken cancellationToken) =>
        [.. (await this._library.GetMixAsync(itemRef, cancellationToken)).Select(this.QueueTrackOf)];

    /// <inheritdoc/>
    protected override Task SetFavoriteAsync(string trackRef, bool favorite, CancellationToken cancellationToken) =>
        this.Calls.SendAsync(
            this._client,
            favorite ? HttpMethod.Post : HttpMethod.Delete,
            $"UserFavoriteItems/{LibraryRef.Parse(trackRef, LibraryKeys.Track).Id}",
            cancellationToken);

    /// <inheritdoc/>
    /// <remarks>
    /// The server counts a play at each start it is told, and shows again a track that goes on after its end from its
    /// progress; it keeps no position of a track of music
    /// </remarks>
    protected override Task TellAsync(Listening listening, CancellationToken cancellationToken)
    {
        string path = listening.Stage switch
        {
            ListeningStage.Started => "Sessions/Playing",
            ListeningStage.Progress or ListeningStage.Paused => "Sessions/Playing/Progress",
            _ => "Sessions/Playing/Stopped",
        };
        JellyfinPlayback playback = new JellyfinPlayback(
            JellyfinLibrary.TrackIdOf(listening.Track),
            TimeSpan.FromSeconds(listening.Position).Ticks,
            listening.Stage == ListeningStage.Paused,
            true,
            "DirectPlay");
        return this.Calls.CallAsync(
            token => this._client.PostAsync(path, playback, JellyfinJsonContext.Default.JellyfinPlayback, token),
            cancellationToken);
    }

    /// <summary>
    /// Follows the changes the server tells until the connection ends
    /// </summary>
    /// <param name="cancellationToken">Ends the session</param>
    protected override async Task SessionAsync(CancellationToken cancellationToken)
    {
        if (await this._client.ProblemAsync(cancellationToken) is string problem)
            throw new InvalidDataException(problem);

        await this._client.CheckAccessAsync(cancellationToken);
        using CancellationTokenSource session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            using ClientWebSocket socket = await this._client.OpenSocketAsync(cancellationToken);
            // The library may have changed while nobody listened
            this._library.Forget();
            this.Connection.Connected();
            Task[] loops = [this.FollowAsync(socket, session.Token), this.CheckAsync(socket, session.Token)];
            Task ended = await Task.WhenAny(loops);
            // The other one uses the socket until it stops
            await session.CancelAsync();
            await Task.WhenAll(loops).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await ended;
        }
        catch (WebSocketException error)
        {
            throw new IOException($"web socket: {error.Message}", error);
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Takes the messages of the server
    /// </summary>
    /// <param name="socket">The web socket</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <exception cref="IOException">The server closed the socket</exception>
    /// <exception cref="InvalidDataException">
    /// A message is larger than <see cref="MaxMessage"/>: the next session reads the library again
    /// </exception>
    private async Task FollowAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[16 * 1024];
        using MemoryStream text = new MemoryStream();
        while (true)
        {
            ValueWebSocketReceiveResult read = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);
            if (read.MessageType == WebSocketMessageType.Close)
                throw new IOException("the server closed the web socket");

            if (text.Length + read.Count > MaxMessage)
                throw new InvalidDataException("the server sent a message too large");

            text.Write(buffer, 0, read.Count);
            if (!read.EndOfMessage)
                continue;

            this.Take(JsonSerializer.Deserialize(
                text.GetBuffer().AsSpan(0, (int)text.Length), JellyfinJsonContext.Default.JellyfinMessage));
            text.SetLength(0);
        }
    }

    /// <summary>
    /// Takes a message of the server
    /// </summary>
    /// <param name="message">The message</param>
    private void Take(JellyfinMessage? message)
    {
        switch (message?.MessageType)
        {
            case "LibraryChanged":
                this._library.Forget();
                break;
            case "UserDataChanged":
                JellyfinUserDataChange? change = message.Data?.Deserialize(
                    JellyfinJsonContext.Default.JellyfinUserDataChange);
                foreach (JellyfinUserData item in change?.UserDataList ?? [])
                    this.TakeFavorite($"{LibraryKeys.Track}:{item.ItemId}", item.IsFavorite);
                break;
        }
    }

    /// <summary>
    /// Keeps the web socket open, and checks that the server still takes the token
    /// </summary>
    /// <param name="socket">The web socket</param>
    /// <param name="cancellationToken">Stops the checks</param>
    private async Task CheckAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        byte[] alive = JsonSerializer.SerializeToUtf8Bytes(
            new JellyfinMessage("KeepAlive"), JellyfinJsonContext.Default.JellyfinMessage);
        while (true)
        {
            await Task.Delay(s_checkInterval, cancellationToken);
            await this._client.CheckAccessAsync(cancellationToken);
            await socket.SendAsync(alive, WebSocketMessageType.Text, true, cancellationToken);
        }
    }

    /// <summary>
    /// A track of the library as one of a queue, whose file comes as it is on the server
    /// </summary>
    /// <param name="track">The track</param>
    /// <returns>The track</returns>
    private QueueTrack QueueTrackOf(JellyfinItem track) => new QueueTrack(
        JellyfinLibrary.TrackOf(track),
        new HttpTrackFile(
            this._client.Http,
            () => this._client.Request(
                HttpMethod.Get, $"Audio/{track.Id}/stream", new Parameter("static", "true")),
            this._client.ProblemAsync),
        QueueTrack.FormatOf(Path.GetExtension(track.Path)),
        track.UserData?.IsFavorite == true);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override ControlCapabilities Capabilities => s_capabilities;

    /// <inheritdoc/>
    protected override IServerLibrary Library => this._library;

    #endregion
}
