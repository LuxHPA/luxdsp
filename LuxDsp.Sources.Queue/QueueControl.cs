// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Threading.Channels;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// The players of a music server that gives a library and files but plays nothing itself: LuxDSP keeps the queue of
/// each player in memory for as long as the source runs. The control of the music server derives from it and adds the
/// library; its members then are those of <see cref="IPlayerControl"/> for the players.
/// </summary>
public abstract class QueueControl
{
    #region Fields

    /// <summary>
    /// Guards <see cref="_queues"/> and the publication of <see cref="Players"/>
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The queue of each player seen since the source started, by the id of the player
    /// </summary>
    private readonly Dictionary<string, PlayerQueue> _queues =
        new Dictionary<string, PlayerQueue>(StringComparer.Ordinal);

    /// <summary>
    /// Guards <see cref="_favoriteChanges"/>, and shows the favorites in the order of the changes
    /// </summary>
    private readonly Lock _favoriteGate = new Lock();

    /// <summary>
    /// How many times the users of LuxDSP changed the favorite of each track, by the reference of the track
    /// </summary>
    private readonly Dictionary<string, int> _favoriteChanges = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>
    /// What the players heard and <see cref="ReportListeningAsync"/> has not told the music server yet
    /// </summary>
    private readonly Channel<Listening> _listenings = Channel.CreateUnbounded<Listening>();

    #endregion

    #region Events

    /// <inheritdoc cref="IPlayerControl.PlayerChanged"/>
    public event Action<string>? PlayerChanged;

    #endregion

    #region Public methods

    /// <inheritdoc cref="IPlayerControl.Attach"/>
    public IPlayerLink Attach(PlayerIdentity player) => this.QueueOf(player);

    /// <summary>
    /// Opens a session of a player with its queue, which goes on when it was playing at the end of the last session
    /// </summary>
    /// <param name="player">The player</param>
    /// <returns>The session</returns>
    public Session Connect(PlayerIdentity player)
    {
        QueueSession session = this.QueueOf(player).Connect(player);
        return new Session(session, session);
    }

    /// <inheritdoc cref="IPlayerControl.Follow"/>
    public IDisposable Follow(string playerId)
    {
        // The queues are in memory: what a player shows is current without following it
        return new FollowHandle(() => { });
    }

    /// <inheritdoc cref="IPlayerControl.Snapshot"/>
    public PlayerSnapshot? Snapshot(string playerId)
    {
        lock (this._gate)
            return this._queues.GetValueOrDefault(playerId)?.Snapshot();
    }

    /// <inheritdoc cref="IPlayerControl.GetQueueAsync"/>
    public Task<QueuePage> GetQueueAsync(string playerId, int offset, int count, CancellationToken cancellationToken) =>
        Task.FromResult(this.KnownPlayer(playerId).Page(offset, count));

    /// <inheritdoc cref="IPlayerControl.ExecuteAsync"/>
    public async Task ExecuteAsync(string playerId, PlayerCommand command, CancellationToken cancellationToken)
    {
        PlayerQueue queue = this.KnownPlayer(playerId);
        switch (command)
        {
            case PlayerCommand.AddFavorite or PlayerCommand.RemoveFavorite:
                QueueTrack track = queue.CurrentTrack
                    ?? throw new ControlException(ControlErrorKind.NotFound, "the player has no current track");
                if (track.Favorite is null)
                    throw new ControlException(ControlErrorKind.NotSupported, "the current track cannot be a favorite");
                bool favorite = command is PlayerCommand.AddFavorite;
                await this.SetFavoriteAsync(track.Track.Ref, favorite, cancellationToken);
                lock (this._favoriteGate)
                {
                    this._favoriteChanges[track.Track.Ref] = this.FavoriteChanges(track.Track.Ref) + 1;
                    this.TakeFavorite(track.Track.Ref, favorite);
                }
                break;
            case PlayerCommand.SaveQueue save:
                await this.SaveQueueAsync(save.Name, queue.Tracks, cancellationToken);
                break;
            default:
                queue.Execute(command);
                break;
        }
    }

    /// <inheritdoc cref="IPlayerControl.PlayAsync"/>
    public async Task<PlayResult> PlayAsync(string playerId, ItemPlay play, CancellationToken cancellationToken)
    {
        PlayerQueue queue = this.KnownPlayer(playerId);
        if (play.From.HasValue && play.Action != ItemAction.PlayNow)
            throw new ControlException(ControlErrorKind.NotSupported, "only playing now starts from a track");

        await queue.Plays.WaitAsync(cancellationToken);
        try
        {
            IReadOnlyList<QueueTrack> tracks = play.Action == ItemAction.StartRadio
                ? await this.GetRadioTracksAsync(play.Ref, cancellationToken)
                : await this.GetQueueTracksAsync(play.Ref, cancellationToken);
            switch (play.Action)
            {
                case ItemAction.PlayNext:
                    queue.Insert(tracks);
                    return new PlayResult(ActionOutcome.None);
                case ItemAction.AddToQueue:
                    queue.Add(tracks);
                    return new PlayResult(ActionOutcome.None);
                case ItemAction.StartRadio:
                    // The track the radio starts from plays first, also when the player shuffles
                    queue.Load(tracks, 0, false);
                    return new PlayResult(ActionOutcome.NowPlaying);
                default:
                    queue.Load(tracks, play.From, play.Action == ItemAction.PlayShuffled);
                    return new PlayResult(ActionOutcome.NowPlaying);
            }
        }
        finally
        {
            queue.Plays.Release();
        }
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// The tracks of an item, in their order
    /// </summary>
    /// <param name="itemRef">The reference of the item, as in <see cref="ItemPlay"/></param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The tracks</returns>
    /// <exception cref="ControlException">The music server does not give them</exception>
    protected abstract Task<IReadOnlyList<QueueTrack>> GetQueueTracksAsync(
        string itemRef, CancellationToken cancellationToken);

    /// <summary>
    /// The tracks of the radio the music server makes from an item whose reference starts one
    /// </summary>
    /// <param name="itemRef">The reference of the item</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The tracks, in the order they play</returns>
    /// <exception cref="ControlException">The music server does not give them</exception>
    protected virtual Task<IReadOnlyList<QueueTrack>> GetRadioTracksAsync(
        string itemRef, CancellationToken cancellationToken) =>
        throw new ControlException(ControlErrorKind.NotSupported, "the music server makes no radio");

    /// <summary>
    /// Adds a track to the favorites of the music server, or takes it from them
    /// </summary>
    /// <param name="trackRef">
    /// The <see cref="Track.Ref"/> of a track whose <see cref="QueueTrack.Favorite"/> is set
    /// </param>
    /// <param name="favorite">Whether the track becomes a favorite</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <exception cref="ControlException">The music server did not take the change</exception>
    protected abstract Task SetFavoriteAsync(string trackRef, bool favorite, CancellationToken cancellationToken);

    /// <summary>
    /// Saves the queue of a player as a playlist of the music server
    /// </summary>
    /// <param name="name">The name of the playlist</param>
    /// <param name="tracks">The tracks, in the order they play</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <exception cref="ControlException">The music server did not take the playlist</exception>
    protected abstract Task SaveQueueAsync(
        string name, IReadOnlyList<Track> tracks, CancellationToken cancellationToken);

    /// <summary>
    /// Tells the music server what a player hears. A track the engine only has ready is not told: a listening starts
    /// once the track is heard.
    /// </summary>
    /// <param name="listening">The stage of the listening</param>
    /// <param name="cancellationToken">Stops the requests</param>
    protected abstract Task ReportAsync(Listening listening, CancellationToken cancellationToken);

    /// <summary>
    /// Runs <see cref="ReportAsync"/> on what the players hear, one at a time and in order, until
    /// <paramref name="cancellationToken"/> is cancelled. The control calls it once, for as long as it runs.
    /// </summary>
    /// <param name="cancellationToken">Ends the reports</param>
    protected async Task ReportListeningAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (Listening listening in this._listenings.Reader.ReadAllAsync(cancellationToken))
                await this.ReportAsync(listening, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!cancellationToken.IsCancellationRequested)
                throw;
        }
    }

    /// <summary>
    /// Shows a track as a favorite or not in every queue that has it
    /// </summary>
    /// <param name="trackRef">The reference of the track</param>
    /// <param name="favorite">Whether the track is among the favorites</param>
    protected void TakeFavorite(string trackRef, bool favorite)
    {
        PlayerQueue[] queues;
        lock (this._gate)
            queues = [.. this._queues.Values];
        foreach (PlayerQueue queue in queues)
            queue.TakeFavorite(trackRef, favorite);
    }

    /// <summary>
    /// Reads from the music server whether a track is a favorite, which another program may have changed, and shows it
    /// unless the user changed it here during the read
    /// </summary>
    /// <param name="trackRef">The reference of the track</param>
    /// <param name="read">Reads whether the track is among the favorites</param>
    protected virtual async Task ReadFavoriteAsync(string trackRef, Func<Task<bool>> read)
    {
        int before;
        lock (this._favoriteGate)
            before = this.FavoriteChanges(trackRef);
        bool favorite = await read();
        lock (this._favoriteGate)
        {
            if (this.FavoriteChanges(trackRef) == before)
                this.TakeFavorite(trackRef, favorite);
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// How many times the favorite of a track changed. The caller holds <see cref="_favoriteGate"/>.
    /// </summary>
    /// <param name="trackRef">The reference of the track</param>
    /// <returns>The changes</returns>
    private int FavoriteChanges(string trackRef) => this._favoriteChanges.GetValueOrDefault(trackRef);

    /// <summary>
    /// The queue of a player, empty the first time
    /// </summary>
    /// <param name="player">The player</param>
    /// <returns>The queue</returns>
    private PlayerQueue QueueOf(PlayerIdentity player)
    {
        lock (this._gate)
        {
            PlayerQueue? queue = this._queues.GetValueOrDefault(player.Id);
            if (queue is null)
            {
                queue = new PlayerQueue(
                    player,
                    () => this.OnChanged(player.Id),
                    listening => this._listenings.Writer.TryWrite(listening));
                this._queues.Add(player.Id, queue);
            }
            return queue;
        }
    }

    /// <summary>
    /// The queue of a player that has been here; its commands fail while the player is away
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <returns>The queue</returns>
    /// <exception cref="ControlException">No such player: <see cref="ControlErrorKind.NotFound"/></exception>
    private PlayerQueue KnownPlayer(string playerId)
    {
        lock (this._gate)
        {
            return this._queues.GetValueOrDefault(playerId)
                ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown player {playerId}");
        }
    }

    /// <summary>
    /// Tells the change of a player, and the players when the change shows in their list
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    private void OnChanged(string playerId)
    {
        lock (this._gate)
        {
            this.Players.PublishChanged(
                this._queues.Values.Select(queue => queue.Listed).OfType<PlayerEntry>().ToList());
        }
        this.PlayerChanged?.Invoke(playerId);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The curve of the volumes of the players, on which volume 0 is silence
    /// </summary>
    public static VolumeCurve VolumeCurve => LmsVolume.SqueezePlay;

    /// <inheritdoc cref="IPlayerControl.Players"/>
    public Watch<IReadOnlyList<PlayerEntry>> Players { get; } =
        new Watch<IReadOnlyList<PlayerEntry>>(Array.Empty<PlayerEntry>());

    #endregion
}
