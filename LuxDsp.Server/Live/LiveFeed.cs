// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.SignalR;
using LuxDsp.Engine;
using LuxDsp.Engine.Players;
using LuxDsp.Server.Api;
using LuxDsp.Server.Security;
using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources;
using LuxHPA.Api;
using LuxHPA.Api.Json;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

namespace LuxDsp.Server.Live;

/// <summary>
/// The state the live hub publishes and its connections. A new state is published within <see cref="s_changeSettle"/>
/// of a change of the players, the settings, the profiles or the control of the music server, every
/// <see cref="s_interval"/> while a player plays, for the position and the live measures, and when a read of the state
/// finds it changed; each publication takes the next revision and goes to every connection. Each connection has its own
/// sender, so that a slow connection holds up no other: a state it has not started to receive when the next one is
/// published is replaced by the next one. Every <see cref="s_interval"/>, and before each publication, the session of
/// every connection is checked again and the connections of ended sessions are closed. All connections close when the
/// server stops
/// </summary>
public sealed class LiveFeed : BackgroundService
{
    #region Static fields

    /// <summary>
    /// Time a change waits for the ones that follow it, so that a burst publishes one state
    /// </summary>
    private static readonly TimeSpan s_changeSettle = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Time between two checks of the sessions, and between two states while a player plays
    /// </summary>
    private static readonly TimeSpan s_interval = TimeSpan.FromSeconds(1);

    #endregion

    #region Fields

    /// <summary>
    /// The registry of the players
    /// </summary>
    private readonly PlayerRegistry _players;

    /// <summary>
    /// The stored settings
    /// </summary>
    private readonly SettingsStore _settings;

    /// <summary>
    /// The source of the server
    /// </summary>
    private readonly SourceHost _sources;

    /// <summary>
    /// The sources, which map the settings of their kind
    /// </summary>
    private readonly SourceApis _apis;

    /// <summary>
    /// The probe of the Vulkan engine
    /// </summary>
    private readonly VulkanEngine _vulkan;

    /// <summary>
    /// The envelopes of the tracks the players play
    /// </summary>
    private readonly WaveformFeed _waveforms;

    /// <summary>
    /// The sessions of the API, which the connections are checked against
    /// </summary>
    private readonly AuthService _auth;

    /// <summary>
    /// The clients of the live hub
    /// </summary>
    private readonly IHubContext<LiveHub> _hub;

    /// <summary>
    /// Cancelled when the server stops
    /// </summary>
    private readonly CancellationToken _stopping;

    /// <summary>
    /// Marked at every change of a profile
    /// </summary>
    private readonly Watch<ulong> _profiles = new Watch<ulong>(0);

    /// <summary>
    /// The open connections by id
    /// </summary>
    private readonly ConcurrentDictionary<string, Connection> _connections = new ConcurrentDictionary<string, Connection>();

    /// <summary>
    /// Held while the state is published, so that the revisions enter every outbox in order
    /// </summary>
    private readonly SemaphoreSlim _publishing = new SemaphoreSlim(1, 1);

    /// <summary>
    /// The state last published
    /// </summary>
    private LiveSnapshot _current;

    /// <summary>
    /// The JSON of the state last published
    /// </summary>
    private byte[] _currentJson;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the feed with the state of the server now as its first revision
    /// </summary>
    /// <param name="players">The registry of the players</param>
    /// <param name="settings">The stored settings</param>
    /// <param name="sources">The source of the server</param>
    /// <param name="apis">The sources, which map the settings of their kind</param>
    /// <param name="vulkan">The probe of the Vulkan engine</param>
    /// <param name="waveforms">The envelopes of the tracks the players play</param>
    /// <param name="auth">The sessions of the API</param>
    /// <param name="hub">The clients of the live hub</param>
    /// <param name="lifetime">The lifetime of the application</param>
    public LiveFeed(
        PlayerRegistry players,
        SettingsStore settings,
        SourceHost sources,
        SourceApis apis,
        VulkanEngine vulkan,
        WaveformFeed waveforms,
        AuthService auth,
        IHubContext<LiveHub> hub,
        IHostApplicationLifetime lifetime)
    {
        this._players = players;
        this._settings = settings;
        this._sources = sources;
        this._apis = apis;
        this._vulkan = vulkan;
        this._waveforms = waveforms;
        this._auth = auth;
        this._hub = hub;
        this._stopping = lifetime.ApplicationStopping;
        ControlSnapshot snapshot = LiveSnapshots.Create(players, settings, sources, apis, vulkan, waveforms);
        this._current = new LiveSnapshot(snapshot, 1);
        this._currentJson = JsonSerializer.SerializeToUtf8Bytes(snapshot, ApiJsonContext.Relaxed.ControlSnapshot);
        this._stopping.Register(() =>
        {
            foreach (Connection connection in this._connections.Values)
                connection.Context.Abort();
        });
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Follows the connection <paramref name="context"/> of the session <paramref name="token"/>
    /// </summary>
    /// <param name="context">The connection</param>
    /// <param name="token">The token of the session of the connection</param>
    public void Add(HubCallerContext context, string token)
    {
        // The latest state only, in place of an older one the connection has not received yet
        Channel<LiveSnapshot> outbox = Channel.CreateBounded<LiveSnapshot>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        this._connections[context.ConnectionId] = new Connection(context, token, outbox);
        if (this._stopping.IsCancellationRequested)
            context.Abort();
        ISingleClientProxy client = this._hub.Clients.Client(context.ConnectionId);
        _ = Task.Run(() => this.SendAsync(outbox, client));
    }

    /// <summary>
    /// Stops following the connection <paramref name="connectionId"/>
    /// </summary>
    /// <param name="connectionId">The id of the connection</param>
    public void Remove(string connectionId)
    {
        if (this._connections.TryRemove(connectionId, out Connection? connection))
            connection.Outbox.Writer.Complete();
    }

    /// <summary>
    /// The state for the connection <paramref name="connectionId"/>, read now: a state that differs from the last
    /// published one is published first, so that every connection receives its revision or a later one
    /// </summary>
    /// <param name="connectionId">The id of the connection</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The state with its revision</returns>
    /// <exception cref="HubException">The session of the connection has ended</exception>
    public async Task<LiveSnapshot> ReadAsync(string connectionId, CancellationToken cancellation)
    {
        LiveSnapshot published = await this.PublishAsync(false, cancellation);
        return this._connections.ContainsKey(connectionId) ? published : throw new HubException("The session has ended");
    }

    /// <summary>
    /// Publishes the state with the profile revision after a profile was created, changed or removed
    /// </summary>
    public void NotifyProfilesChanged() => this._profiles.Publish(this._players.ProfilesRevision);

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, this._stopping);
        CancellationToken token = stop.Token;
        Task changed = this.WatchChangesAsync(token);
        try
        {
            while (true)
            {
                Task tick = Task.Delay(s_interval, token);
                if (await Task.WhenAny(changed, tick) == changed)
                {
                    await Task.Delay(s_changeSettle, token);
                    changed = this.WatchChangesAsync(token);
                }
                else
                {
                    await tick;
                }

                await this.PublishAsync(true, token);
            }
        }
        catch (OperationCanceledException)
        {
            if (!token.IsCancellationRequested)
                throw;
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A task that completes at the next change of the players, the settings, the profiles or the control
    /// </summary>
    /// <param name="token">Stops the wait for the players</param>
    /// <returns>The wait for the next change</returns>
    private Task WatchChangesAsync(CancellationToken token)
    {
        // The versions are read before the state, so that a change made while the state is read wakes the loop again
        ulong presence = this._players.PresenceVersion;
        ulong settings = this._settings.Playback.Current.Version;
        ulong profiles = this._profiles.Current.Version;
        ulong sources = this._sources.Changed.Current.Version;
        return Task.WhenAny(
            this._players.WaitForPresenceChangeAsync(presence, token),
            this._settings.Playback.ChangedSince(settings),
            this._profiles.ChangedSince(profiles),
            this._sources.Changed.ChangedSince(sources));
    }

    /// <summary>
    /// Closes the connections of ended sessions, then publishes the state if it differs from the last published one,
    /// or if <paramref name="whilePlaying"/> and a player plays
    /// </summary>
    /// <param name="whilePlaying">Whether a player that plays makes the state differ</param>
    /// <param name="cancellation">Cancels the wait for the publication</param>
    /// <returns>The last published state</returns>
    private async Task<LiveSnapshot> PublishAsync(bool whilePlaying, CancellationToken cancellation)
    {
        await this._publishing.WaitAsync(cancellation);
        try
        {
            Dictionary<string, bool> sessions = new Dictionary<string, bool>();
            foreach (KeyValuePair<string, Connection> entry in this._connections)
            {
                if (!sessions.TryGetValue(entry.Value.Token, out bool valid))
                {
                    valid = await this._auth.IsValidTokenAsync(entry.Value.Token);
                    sessions[entry.Value.Token] = valid;
                }
                if (!valid)
                {
                    this.Remove(entry.Key);
                    entry.Value.Context.Abort();
                }
            }

            ControlSnapshot snapshot = LiveSnapshots.Create(this._players, this._settings, this._sources, this._apis, this._vulkan, this._waveforms);
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(snapshot, ApiJsonContext.Relaxed.ControlSnapshot);
            bool playing = whilePlaying && snapshot.Players.Any(player => player.Playback?.State == PlaybackState.Playing);
            if (!playing && json.AsSpan().SequenceEqual(this._currentJson))
                return this._current;

            LiveSnapshot published = new LiveSnapshot(snapshot, this._current.Revision + 1);
            this._current = published;
            this._currentJson = json;
            foreach (Connection connection in this._connections.Values)
                connection.Outbox.Writer.TryWrite(published);
            return published;
        }
        finally
        {
            this._publishing.Release();
        }
    }

    /// <summary>
    /// Sends to <paramref name="client"/> each state that enters <paramref name="outbox"/>, until the connection is
    /// removed or the server stops
    /// </summary>
    /// <param name="outbox">The outbox of the connection</param>
    /// <param name="client">The client of the connection</param>
    private async Task SendAsync(Channel<LiveSnapshot> outbox, ISingleClientProxy client)
    {
        try
        {
            await foreach (LiveSnapshot published in outbox.Reader.ReadAllAsync(this._stopping))
                await client.SendAsync("Changed", published.Snapshot, published.Revision, this._stopping);
        }
        catch (OperationCanceledException)
        {
            if (!this._stopping.IsCancellationRequested)
                throw;
        }
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A connection with its session token and the states waiting for its sender
    /// </summary>
    /// <param name="Context">The connection</param>
    /// <param name="Token">The token of the session of the connection</param>
    /// <param name="Outbox">The latest state the sender has not started to send</param>
    private sealed record Connection(HubCallerContext Context, string Token, Channel<LiveSnapshot> Outbox);

    #endregion
}
