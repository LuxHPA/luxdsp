// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.SignalR;
using LuxDsp.Control;
using LuxDsp.Engine.Players;
using LuxDsp.Server.Api;
using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxHPA.Api.Json;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Live;

/// <summary>
/// The player section of the live hub: each connection follows at most one player of the control of the music server
/// and receives it as <c>Player(snapshot, revision)</c> at each change and every <see cref="s_interval"/> while it
/// plays, and every connection receives the players of the music server as <c>Players(list, revision)</c> when they
/// change. The lists and the players take their revision from one counter that grows for the life of the server. Each
/// connection has one sender that holds the latest player and the latest list published meanwhile and sends them in
/// revision order, so a client that keeps the highest revision it has seen loses neither. The answers of <c>Follow</c>
/// and <c>Players</c> go through the same sender first, with a revision of their own or, when a newer one took its
/// place meanwhile, with that one. A new control moves every connection to the same player on it
/// </summary>
public sealed class PlayerFeed : BackgroundService
{
    #region Static fields

    /// <summary>
    /// Time between two states of a player that plays, for its position
    /// </summary>
    private static readonly TimeSpan s_interval = TimeSpan.FromSeconds(1);

    #endregion

    #region Fields

    /// <summary>
    /// The source of the server, whose control has the players
    /// </summary>
    private readonly SourceHost _sources;

    /// <summary>
    /// The LuxDSP players, some with a fixed volume
    /// </summary>
    private readonly PlayerRegistry _registry;

    /// <summary>
    /// The envelopes of the tracks the LuxDSP players play
    /// </summary>
    private readonly WaveformFeed _waveforms;

    /// <summary>
    /// The clients of the live hub
    /// </summary>
    private readonly IHubContext<LiveHub> _hub;

    /// <summary>
    /// Cancelled when the server stops
    /// </summary>
    private readonly CancellationToken _stopping;

    /// <summary>
    /// The connections by id
    /// </summary>
    private readonly ConcurrentDictionary<string, Follower> _followers = new ConcurrentDictionary<string, Follower>();

    /// <summary>
    /// The players of the control whose snapshot changed, for the loop
    /// </summary>
    private readonly Channel<string> _changedPlayers =
        Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>
    /// Held while a revision is taken and its state enters the outboxes, so that every outbox receives the revisions
    /// in order
    /// </summary>
    private readonly Lock _publishing = new Lock();

    /// <summary>
    /// The revision of the last publication
    /// </summary>
    private ulong _revision;

    /// <summary>
    /// The players last published
    /// </summary>
    private M.PlayerListLive _players = new M.PlayerListLive([], 0);

    /// <summary>
    /// The JSON of the players last published
    /// </summary>
    private byte[] _playersJson = [];

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the feed
    /// </summary>
    /// <param name="sources">The source of the server</param>
    /// <param name="registry">The LuxDSP players</param>
    /// <param name="waveforms">The envelopes of the tracks the LuxDSP players play</param>
    /// <param name="hub">The clients of the live hub</param>
    /// <param name="lifetime">The lifetime of the application</param>
    public PlayerFeed(
        SourceHost sources,
        PlayerRegistry registry,
        WaveformFeed waveforms,
        IHubContext<LiveHub> hub,
        IHostApplicationLifetime lifetime)
    {
        this._sources = sources;
        this._registry = registry;
        this._waveforms = waveforms;
        this._hub = hub;
        this._stopping = lifetime.ApplicationStopping;
        this._sources.PlayerChanged += playerId => this._changedPlayers.Writer.TryWrite(playerId);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the sender of the connection <paramref name="connectionId"/>
    /// </summary>
    /// <param name="connectionId">The id of the connection</param>
    public void Add(string connectionId)
    {
        Follower follower = new Follower();
        this._followers[connectionId] = follower;
        ISingleClientProxy client = this._hub.Clients.Client(connectionId);
        _ = Task.Run(() => this.SendAsync(follower, client));
    }

    /// <summary>
    /// Stops following for the connection <paramref name="connectionId"/>
    /// </summary>
    /// <param name="connectionId">The id of the connection</param>
    public void Remove(string connectionId)
    {
        if (this._followers.TryRemove(connectionId, out Follower? follower))
        {
            lock (follower.Gate)
            {
                follower.Handle?.Dispose();
                follower.Handle = null;
            }
            follower.Wake.Writer.Complete();
        }
    }

    /// <summary>
    /// Follows <paramref name="playerId"/> for the connection <paramref name="connectionId"/> in place of the player it
    /// followed, or none, and sends the player now once what was published before it is sent
    /// </summary>
    /// <param name="connectionId">The id of the connection</param>
    /// <param name="playerId">The id of the player to follow, or <see langword="null"/> for none</param>
    /// <param name="cancellationToken">Cancels the wait for the sender</param>
    /// <returns>The player now, with its revision</returns>
    /// <exception cref="HubException">The connection has ended</exception>
    public async Task<M.PlayerLive> FollowAsync(string connectionId, string? playerId, CancellationToken cancellationToken)
    {
        Follower follower = this._followers.GetValueOrDefault(connectionId) ?? throw new HubException("The session has ended");
        IPlayerControl? control = this._sources.Control;
        M.PlayerLive live;
        lock (follower.Gate)
        {
            follower.Handle?.Dispose();
            follower.PlayerId = playerId;
            follower.Control = control;
            follower.Handle = playerId is not null ? control?.Follow(playerId) : null;
            live = this.Enqueue(follower, playerId is null ? null : control?.Snapshot(playerId));
        }
        await SentAsync(follower, live.Revision, cancellationToken);
        return live;
    }

    /// <summary>
    /// A player of the music server with what LuxDSP knows of it, when it is a LuxDSP player
    /// </summary>
    /// <param name="control">The control of the music server</param>
    /// <param name="snapshot">The player on the music server</param>
    /// <returns>Its API model</returns>
    public M.PlayerSnapshot ModelOf(IPlayerControl control, PlayerSnapshot snapshot) => snapshot.ToModel(
        this._waveforms.OfControlPlayer(snapshot.Player.Id), this.HasFixedVolume(control, snapshot.Player.Id));

    /// <summary>
    /// The players of the music server now, published first to every connection when they changed, then sent to
    /// <paramref name="connectionId"/> with a revision of their own
    /// </summary>
    /// <param name="connectionId">The id of the connection</param>
    /// <param name="cancellationToken">Cancels the wait for the sender</param>
    /// <returns>The players with their revision</returns>
    /// <exception cref="HubException">The connection has ended</exception>
    public async Task<M.PlayerListLive> PlayersAsync(string connectionId, CancellationToken cancellationToken)
    {
        Follower follower = this._followers.GetValueOrDefault(connectionId) ?? throw new HubException("The session has ended");
        this.PublishPlayers();
        M.PlayerListLive live;
        lock (this._publishing)
        {
            live = new M.PlayerListLive(this._players.Players, ++this._revision);
            follower.Players = live;
            follower.Wake.Writer.TryWrite(true);
        }
        await SentAsync(follower, live.Revision, cancellationToken);
        return live;
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, this._stopping);
        CancellationToken token = stop.Token;
        try
        {
            Task presence = this._registry.WaitForPresenceChangeAsync(this._registry.PresenceVersion, token);
            while (true)
            {
                ulong sources = this._sources.Changed.Current.Version;
                Task tick = Task.Delay(s_interval, token);
                Task changed = await Task.WhenAny(
                    this._sources.Changed.ChangedSince(sources),
                    this._changedPlayers.Reader.WaitToReadAsync(token).AsTask(),
                    presence,
                    tick);
                await changed;
                if (changed == tick)
                {
                    foreach (Follower follower in this._followers.Values)
                        this.Send(follower, snapshot => snapshot?.Player.State == PlayState.Playing);
                    continue;
                }

                this.PublishPlayers();
                this.SendChangedPlayers();
                if (presence.IsCompleted)
                {
                    presence = this._registry.WaitForPresenceChangeAsync(this._registry.PresenceVersion, token);
                    foreach (Follower follower in this._followers.Values)
                    {
                        this.Send(
                            follower,
                            snapshot => snapshot is not null
                                && this.HasFixedVolume(follower.Control!, snapshot.Player.Id) != follower.FixedVolume);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
                throw;
            foreach (string connectionId in this._followers.Keys)
                this.Remove(connectionId);
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Sends to <paramref name="client"/> the latest player and list that enter the outbox of
    /// <paramref name="follower"/>, in revision order, until the connection is removed or the server stops
    /// </summary>
    /// <param name="follower">The connection</param>
    /// <param name="client">The client of the connection</param>
    private async Task SendAsync(Follower follower, ISingleClientProxy client)
    {
        try
        {
            await foreach (bool _ in follower.Wake.Reader.ReadAllAsync(this._stopping))
            {
                M.PlayerLive? player;
                M.PlayerListLive? players;
                lock (this._publishing)
                {
                    player = follower.Player;
                    players = follower.Players;
                    follower.Player = null;
                    follower.Players = null;
                }
                if (player is null && players is null)
                    continue;

                if (players is not null && (player is null || players.Revision < player.Revision))
                    await client.SendAsync("Players", players.Players, players.Revision, this._stopping);
                if (player is not null)
                    await client.SendAsync("Player", player.Snapshot, player.Revision, this._stopping);
                if (players is not null && player is not null && players.Revision > player.Revision)
                    await client.SendAsync("Players", players.Players, players.Revision, this._stopping);
                follower.Sent.Publish(Math.Max(player?.Revision ?? 0, players?.Revision ?? 0));
            }
        }
        catch (OperationCanceledException)
        {
            if (!this._stopping.IsCancellationRequested)
                throw;
        }
    }

    /// <summary>
    /// Sends the followed player of every connection whose player changed, and moves every connection to the same
    /// player on a new control
    /// </summary>
    private void SendChangedPlayers()
    {
        IPlayerControl? control = this._sources.Control;
        HashSet<string> players = new HashSet<string>();
        while (this._changedPlayers.Reader.TryRead(out string? playerId))
            players.Add(playerId);
        foreach (Follower follower in this._followers.Values)
        {
            bool moved;
            lock (follower.Gate)
            {
                moved = follower.Control != control;
                if (moved)
                {
                    follower.Handle?.Dispose();
                    follower.Control = control;
                    follower.Handle = follower.PlayerId is string id ? control?.Follow(id) : null;
                }
            }
            this.Send(follower, _ => moved || (follower.PlayerId is string followed && players.Contains(followed)));
        }
    }

    /// <summary>
    /// Sends the followed player of <paramref name="follower"/> when <paramref name="when"/> says so
    /// </summary>
    /// <param name="follower">The connection</param>
    /// <param name="when">Tells from the player's snapshot whether to send it</param>
    private void Send(Follower follower, Func<PlayerSnapshot?, bool> when)
    {
        lock (follower.Gate)
        {
            PlayerSnapshot? snapshot = follower.PlayerId is string id ? follower.Control?.Snapshot(id) : null;
            if (when(snapshot))
                this.Enqueue(follower, snapshot);
        }
    }

    /// <summary>
    /// Whether a player of the music server is a LuxDSP player with a fixed volume
    /// </summary>
    /// <param name="control">The control of the music server</param>
    /// <param name="playerId">The id of the player on the music server</param>
    /// <returns>True when it is</returns>
    private bool HasFixedVolume(IPlayerControl control, string playerId) =>
        control.Players.Current.Value.FirstOrDefault(player => player.Id == playerId) is PlayerEntry entry
        && this._registry.HasFixedVolume(entry.LuxDspPlayerId);

    /// <summary>
    /// Puts <paramref name="snapshot"/> in the outbox of <paramref name="follower"/> with the next revision
    /// </summary>
    /// <param name="follower">The connection</param>
    /// <param name="snapshot">The player to send, or <see langword="null"/> for none</param>
    /// <returns>The player with its revision</returns>
    private M.PlayerLive Enqueue(Follower follower, PlayerSnapshot? snapshot)
    {
        M.PlayerSnapshot? model = null;
        if (snapshot is not null)
        {
            follower.FixedVolume = this.HasFixedVolume(follower.Control!, snapshot.Player.Id);
            model = this.ModelOf(follower.Control!, snapshot);
        }
        lock (this._publishing)
        {
            M.PlayerLive live = new M.PlayerLive(model, ++this._revision);
            follower.Player = live;
            follower.Wake.Writer.TryWrite(true);
            return live;
        }
    }

    /// <summary>
    /// Waits until the sender of <paramref name="follower"/> has sent <paramref name="revision"/>
    /// </summary>
    /// <param name="follower">The connection</param>
    /// <param name="revision">The revision to wait for</param>
    /// <param name="cancellationToken">Cancels the wait</param>
    private static async Task SentAsync(Follower follower, ulong revision, CancellationToken cancellationToken)
    {
        while (true)
        {
            (ulong sent, ulong version) = follower.Sent.Current;
            if (sent >= revision)
                return;
            await follower.Sent.ChangedSince(version).WaitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Publishes the players of the music server to every connection when they changed
    /// </summary>
    private void PublishPlayers()
    {
        List<M.PlayerEntry> players = [.. (this._sources.Control?.Players.Current.Value ?? []).Select(ControlModels.ToModel)];
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(players, ApiJsonContext.Relaxed.ListPlayerEntry);
        lock (this._publishing)
        {
            if (json.AsSpan().SequenceEqual(this._playersJson))
                return;
            this._players = new M.PlayerListLive(players, ++this._revision);
            this._playersJson = json;
            foreach (Follower follower in this._followers.Values)
            {
                follower.Players = this._players;
                follower.Wake.Writer.TryWrite(true);
            }
        }
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A connection: the player it follows on which control, and its outbox
    /// </summary>
    private sealed class Follower
    {
        /// <summary>
        /// Serializes the following
        /// </summary>
        public Lock Gate { get; } = new Lock();

        /// <summary>
        /// The id of the player the connection follows, if any
        /// </summary>
        public string? PlayerId { get; set; }

        /// <summary>
        /// The control the player is followed on
        /// </summary>
        public IPlayerControl? Control { get; set; }

        /// <summary>
        /// Ends the following of the player on <see cref="Control"/>
        /// </summary>
        public IDisposable? Handle { get; set; }

        /// <summary>
        /// Whether the player was last sent with the fixed volume of its LuxDSP player
        /// </summary>
        public bool FixedVolume { get; set; }

        /// <summary>
        /// The latest player waiting for the sender, under <see cref="_publishing"/>
        /// </summary>
        public M.PlayerLive? Player { get; set; }

        /// <summary>
        /// The latest list of players waiting for the sender, under <see cref="_publishing"/>
        /// </summary>
        public M.PlayerListLive? Players { get; set; }

        /// <summary>
        /// Wakes the sender when the outbox has something
        /// </summary>
        public Channel<bool> Wake { get; } = Channel.CreateBounded<bool>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

        /// <summary>
        /// The highest revision the sender has sent
        /// </summary>
        public Watch<ulong> Sent { get; } = new Watch<ulong>(0);
    }

    #endregion
}
