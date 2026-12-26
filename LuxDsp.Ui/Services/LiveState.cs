// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxHPA.Api;
using LuxHPA.Api.Json;
using System.Text.Json;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The live state of players and settings, kept up to date through the <see cref="ILiveChannel"/> while a session
/// exists. On every opening of the channel the state is read whole with its revision; then each published state with
/// a higher revision replaces it, and a skipped revision reads the whole state again. When the server refuses the
/// session the channel stops, and the session is checked: the pages go to the login only when the server ends it
/// </summary>
/// <remarks>
/// A player, or the settings, equal to the ones already shown keeps the same instance, and a state equal to the one
/// shown raises nothing: a page compares instances with <see cref="object.ReferenceEquals"/> to skip work on what
/// did not change. The clock of a player, which moves with every state, does not count as a change: it is read with
/// <see cref="PlayerClock"/> and raises <see cref="ClockChanged"/> alone. The events can be raised outside the
/// renderer's thread: a component handles them with <c>InvokeAsync(StateHasChanged)</c>. The channel delivers its
/// events on threads of its own, so the state changes one at a time, and the events are raised after each change
/// </remarks>
public sealed class LiveState : IDisposable
{
    #region Static fields

    /// <summary>
    /// The waits before opening again a channel the server refused while the session exists, one for each refusal in a
    /// row; the last one repeats
    /// </summary>
    private static readonly TimeSpan[] s_refusalDelays =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)];

    #endregion

    #region Fields

    /// <summary>
    /// The connection to the live hub
    /// </summary>
    private readonly ILiveChannel _channel;

    /// <summary>
    /// The session the channel follows
    /// </summary>
    private readonly AuthState _auth;

    /// <summary>
    /// Where a failed read of the state is reported
    /// </summary>
    private readonly ILogger<LiveState> _logger;

    /// <summary>
    /// The players shown, by id, with their JSON without the clock to compare the next state against
    /// </summary>
    private Dictionary<string, ShownPlayer> _players = [];

    /// <summary>
    /// The latest clock reading of each player, in milliseconds
    /// </summary>
    private readonly Dictionary<string, uint> _clocks = [];

    /// <summary>
    /// Guards the state against the threads of the channel and of the readers
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The JSON of the settings shown, to compare the next state against
    /// </summary>
    private byte[] _settingsJson = [];

    /// <summary>
    /// Cancels the work of the open channel; <see langword="null"/> while no session exists
    /// </summary>
    private CancellationTokenSource? _running;

    /// <summary>
    /// The refusals of the channel since it last opened
    /// </summary>
    private int _refusals;

    #endregion

    #region Constructor

    /// <summary>
    /// Connects the state to the channel and follows the session
    /// </summary>
    /// <param name="channel">The connection to the live hub</param>
    /// <param name="auth">The session</param>
    /// <param name="logger">Where a failed read of the state is reported</param>
    public LiveState(ILiveChannel channel, AuthState auth, ILogger<LiveState> logger)
    {
        this._channel = channel;
        this._auth = auth;
        this._logger = logger;
        channel.Opened += this.OnOpened;
        channel.Interrupted += this.OnInterrupted;
        channel.Refused += this.OnRefusedAsync;
        channel.Changed += this.OnChanged;
        auth.Changed += this.Follow;
        this.Follow();
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The latest reading of a player's clock, in milliseconds, which <see cref="Snapshot"/> does not follow
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <returns>The reading; 0 for a player not in the state</returns>
    public uint PlayerClock(string playerId)
    {
        lock (this._gate)
        {
            return this._clocks.GetValueOrDefault(playerId);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this._auth.Changed -= this.Follow;
        this._channel.Opened -= this.OnOpened;
        this._channel.Interrupted -= this.OnInterrupted;
        this._channel.Refused -= this.OnRefusedAsync;
        this._channel.Changed -= this.OnChanged;
        this._running?.Cancel();
        this._running?.Dispose();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Opens the channel while a session exists and closes it when the session ends
    /// </summary>
    private void Follow()
    {
        if (this._auth.Authenticated && this._running is null)
        {
            this._running = new CancellationTokenSource();
            _ = this._channel.StartAsync(this._running.Token);
        }
        else if (!this._auth.Authenticated && this._running is not null)
        {
            this._running.Cancel();
            this._running.Dispose();
            this._running = null;
            _ = this._channel.StopAsync();
            this.MarkStale();
        }
    }

    /// <summary>
    /// Reads the whole state of a channel that opened
    /// </summary>
    /// <returns>A completed task; the read goes on in the background</returns>
    private Task OnOpened()
    {
        // A server that restarted counts its revisions from 1 again
        lock (this._gate)
        {
            this.Revision = 0;
            this._refusals = 0;
        }

        CancellationTokenSource? connection = this._running;
        if (connection is not null)
            _ = this.RefreshAsync(connection.Token);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Marks the state as stale while the channel is down
    /// </summary>
    /// <returns>A completed task</returns>
    private Task OnInterrupted()
    {
        this.MarkStale();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Checks the session the server refused, and opens the channel again when the session still exists, after a wait
    /// that grows with the refusals in a row
    /// </summary>
    /// <returns>A task that completes with the check and the wait</returns>
    private async Task OnRefusedAsync()
    {
        this.MarkStale();
        if (!await this._auth.EnsureAuthenticatedAsync())
            return;

        CancellationTokenSource? connection = this._running;
        if (connection is null)
            return;

        CancellationToken token = connection.Token;
        int refusals;
        lock (this._gate)
        {
            refusals = this._refusals++;
        }
        try
        {
            await Task.Delay(s_refusalDelays[Math.Min(refusals, s_refusalDelays.Length - 1)], token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        _ = this._channel.StartAsync(token);
    }

    /// <summary>
    /// Shows a published state newer than the one shown, and reads the whole state when revisions were skipped
    /// </summary>
    /// <param name="snapshot">The published state</param>
    /// <param name="revision">Its revision</param>
    /// <returns>A completed task; a read of the whole state goes on in the background</returns>
    private Task OnChanged(ControlSnapshot snapshot, ulong revision)
    {
        bool skipped;
        lock (this._gate)
        {
            if (revision <= this.Revision)
                return Task.CompletedTask;
            skipped = this.Revision != 0 && revision != this.Revision + 1;
        }

        this.Apply(snapshot, revision);
        CancellationTokenSource? connection = this._running;
        if (skipped && connection is not null)
            _ = this.RefreshAsync(connection.Token);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Reads the whole state; a failure waits for the next opening of the channel
    /// </summary>
    /// <param name="cancellationToken">Cancels the read when the session ends</param>
    /// <returns>A task that completes with the read</returns>
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            LiveSnapshot live = await this._channel.GetSnapshotAsync(cancellationToken);
            this.Apply(live.Snapshot, live.Revision);
        }
        catch (Exception error)
        {
            if (error is OperationCanceledException)
                throw;
            this._logger.LogWarning(error, "Live state unavailable");
        }
    }

    /// <summary>
    /// Shows a state, keeping the instances of the parts equal to the ones shown; a state older than the one shown,
    /// arrived meanwhile, changes nothing
    /// </summary>
    /// <param name="snapshot">The state</param>
    /// <param name="revision">Its revision</param>
    private void Apply(ControlSnapshot snapshot, ulong revision)
    {
        bool clockMoved;
        bool changed;
        lock (this._gate)
        {
            if (revision < this.Revision)
                return;
            this.Revision = revision;

            byte[] json = JsonSerializer.SerializeToUtf8Bytes(snapshot.Settings, ApiJsonContext.Default.RuntimeSettings);
            bool sameSettings = this.Snapshot is not null && json.AsSpan().SequenceEqual(this._settingsJson);
            RuntimeSettings settings = sameSettings ? this.Snapshot!.Settings : snapshot.Settings;
            this._settingsJson = json;

            List<PlayerStatus> shown = new List<PlayerStatus>(snapshot.Players.Count);
            bool samePlayers = this.Snapshot is not null && this.Snapshot.Players.Count == snapshot.Players.Count;
            Dictionary<string, ShownPlayer> seen = new Dictionary<string, ShownPlayer>(snapshot.Players.Count);
            clockMoved = this._clocks.Count != snapshot.Players.Count
                || snapshot.Players.Exists(player => !this._clocks.TryGetValue(player.Id, out uint clock) || clock != player.PlayerJiffies);
            this._clocks.Clear();
            foreach (PlayerStatus player in snapshot.Players)
            {
                this._clocks[player.Id] = player.PlayerJiffies;
                byte[] playerJson = JsonSerializer.SerializeToUtf8Bytes(player with { PlayerJiffies = 0 }, ApiJsonContext.Default.PlayerStatus);
                PlayerStatus kept = this._players.TryGetValue(player.Id, out ShownPlayer? previous) && playerJson.AsSpan().SequenceEqual(previous.Json) ? previous.Player : player;
                samePlayers = samePlayers && ReferenceEquals(kept, this.Snapshot!.Players[shown.Count]);
                shown.Add(kept);
                seen[player.Id] = new ShownPlayer(kept, playerJson);
            }
            this._players = seen;

            bool sameRejected = this.Snapshot is not null && this.Snapshot.RejectedPlayers.SequenceEqual(snapshot.RejectedPlayers);
            List<RejectedPlayer> rejected = sameRejected ? this.Snapshot!.RejectedPlayers : snapshot.RejectedPlayers;

            bool unchanged = sameSettings && samePlayers && sameRejected && this.Snapshot!.ProfilesVersion == snapshot.ProfilesVersion && this.Snapshot.Control == snapshot.Control;
            if (!unchanged)
                this.Snapshot = new ControlSnapshot(shown, rejected, settings, snapshot.ProfilesVersion, snapshot.Control);
            changed = !unchanged || this.Stale;
            this.Stale = false;
        }

        if (changed)
            this.Changed?.Invoke();
        if (clockMoved)
            this.ClockChanged?.Invoke();
    }

    /// <summary>
    /// Marks the state as stale and raises <see cref="Changed"/> when it was not already
    /// </summary>
    private void MarkStale()
    {
        lock (this._gate)
        {
            if (this.Stale)
                return;
            this.Stale = true;
        }
        this.Changed?.Invoke();
    }

    #endregion

    #region Properties

    /// <summary>
    /// The last state, or <see langword="null"/> before the first one
    /// </summary>
    public ControlSnapshot? Snapshot { get; private set; }

    /// <summary>
    /// The revision of <see cref="Snapshot"/>; 0 while the state of a new connection has not arrived
    /// </summary>
    public ulong Revision { get; private set; }

    /// <summary>
    /// True until the first state and while the channel is down: <see cref="Snapshot"/> may be old, and the controls
    /// that write to the server are disabled
    /// </summary>
    public bool Stale { get; private set; } = true;

    #endregion

    #region Events

    /// <summary>
    /// Raised when <see cref="Snapshot"/> or <see cref="Stale"/> changed
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// Raised when the clock of a player changed
    /// </summary>
    public event Action? ClockChanged;

    #endregion

    #region Nested classes

    /// <summary>
    /// A player shown, with its JSON without the clock to compare the next state against
    /// </summary>
    /// <param name="Player">The player instance shown</param>
    /// <param name="Json">Its JSON without the clock</param>
    private sealed record ShownPlayer(PlayerStatus Player, byte[] Json);

    #endregion
}
