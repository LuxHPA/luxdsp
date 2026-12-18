// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Players;
using LuxDsp.Server.Settings;
using System.Collections.Concurrent;
using System.Diagnostics;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Live;

/// <summary>
/// The envelopes of the tracks the LuxDSP players play, for the messages of the live hub. Every
/// <see cref="s_interval"/> it switches the meters of the streams on while the control of the music server offers
/// <see cref="ControlCapabilities.Waveforms"/>, reads what each player measured and played and the track the control
/// shows on it, following the player on the control while it has a stream
/// </summary>
public sealed class WaveformFeed : BackgroundService
{
    #region Static fields

    /// <summary>
    /// Time between two readings: a fraction of the second the control may tell the position in
    /// </summary>
    private static readonly TimeSpan s_interval = TimeSpan.FromMilliseconds(250);

    #endregion

    #region Fields

    /// <summary>
    /// The registry of the players
    /// </summary>
    private readonly PlayerRegistry _players;

    /// <summary>
    /// The source of the server, whose control has the tracks
    /// </summary>
    private readonly SourceHost _sources;

    /// <summary>
    /// The LuxDSP players by id
    /// </summary>
    private readonly ConcurrentDictionary<string, Metered> _metered = new ConcurrentDictionary<string, Metered>(StringComparer.Ordinal);

    /// <summary>
    /// The id of the LuxDSP player of each player of the control
    /// </summary>
    private volatile IReadOnlyDictionary<string, string> _byControl = new Dictionary<string, string>();

    /// <summary>
    /// The control the players are followed on
    /// </summary>
    private IPlayerControl? _control;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the feed
    /// </summary>
    /// <param name="players">The registry of the players</param>
    /// <param name="sources">The source of the server</param>
    public WaveformFeed(PlayerRegistry players, SourceHost sources)
    {
        this._players = players;
        this._sources = sources;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The envelope of the track of the LuxDSP player <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The id of the LuxDSP player</param>
    /// <returns>The envelope; <see langword="null"/> when none is known</returns>
    public M.Waveform? Of(string playerId) => this._metered.GetValueOrDefault(playerId)?.Waveform.Model();

    /// <summary>
    /// The envelope of the track of the player <paramref name="controlPlayerId"/> of the control, when it is a LuxDSP
    /// player
    /// </summary>
    /// <param name="controlPlayerId">The id of the player on the music server</param>
    /// <returns>The envelope; <see langword="null"/> when none is known</returns>
    public M.Waveform? OfControlPlayer(string controlPlayerId) =>
        this._byControl.GetValueOrDefault(controlPlayerId) is string playerId ? this.Of(playerId) : null;

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new PeriodicTimer(s_interval);
        try
        {
            do
            {
                this.Read();
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            if (!stoppingToken.IsCancellationRequested)
                throw;
        }
        finally
        {
            this.Forget(this._metered.Keys);
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Reads every LuxDSP player once
    /// </summary>
    private void Read()
    {
        IPlayerControl? control = this._sources.Control;
        bool enabled = control?.Capabilities.Waveforms == true;
        this._players.Waveforms = enabled;
        if (control != this._control || !enabled)
        {
            this.Forget(this._metered.Keys);
            this._control = control;
        }
        if (control is null || !enabled)
        {
            this._byControl = new Dictionary<string, string>();
            return;
        }

        Dictionary<string, string> byPlayer = new Dictionary<string, string>(StringComparer.Ordinal);
        Dictionary<string, string> byControl = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (PlayerEntry entry in control.Players.Current.Value)
        {
            if (entry.LuxDspPlayerId is string playerId)
            {
                byPlayer[playerId] = entry.Id;
                byControl[entry.Id] = playerId;
            }
        }
        this._byControl = byControl;

        List<MeteredPlayer> players = this._players.Metered();
        this.Forget([.. this._metered.Keys.Where(id => !players.Any(player => player.Id == id))]);
        double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        foreach (MeteredPlayer player in players)
        {
            Metered metered = this._metered.GetOrAdd(player.Id, _ => new Metered());
            string? controlId = byPlayer.GetValueOrDefault(player.Id);
            if (player.Waveform != metered.Stream)
            {
                metered.Stream = player.Waveform;
                metered.Read = 0;
            }
            // The control keeps the track of a player current only while it is followed
            if (metered.Stream is not null && controlId is not null && metered.ControlId != controlId)
            {
                metered.Following?.Dispose();
                metered.Following = control.Follow(controlId);
                metered.ControlId = controlId;
            }
            else if (metered.Stream is null || controlId is null)
            {
                metered.Following?.Dispose();
                metered.Following = null;
                metered.ControlId = null;
            }

            List<WaveformPoint> points = [];
            if (metered.Stream is WaveformMeter stream)
                metered.Read = stream.Read(metered.Read, points);
            ControlTrack? track = null;
            if (controlId is not null && control.Snapshot(controlId)?.NowPlaying is NowPlaying shown && shown.Duration is > 0 and double duration)
            {
                track = new ControlTrack(
                    string.Join('\n', shown.Ref, shown.Line1, shown.Line2, shown.Line3, duration),
                    duration,
                    shown.Position ?? 0);
            }
            metered.Waveform.Update(new WaveformReading(metered.Stream, metered.Stream?.Heard(), points, track, player.Failed, now));
        }
    }

    /// <summary>
    /// Forgets the players <paramref name="playerIds"/> and stops following them
    /// </summary>
    /// <param name="playerIds">The ids of the LuxDSP players</param>
    private void Forget(IEnumerable<string> playerIds)
    {
        foreach (string playerId in playerIds.ToList())
        {
            if (this._metered.TryRemove(playerId, out Metered? metered))
                metered.Following?.Dispose();
        }
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A LuxDSP player: the stream it plays, how far its points are read, its following on the control and its
    /// envelope
    /// </summary>
    private sealed class Metered
    {
        /// <summary>
        /// The meter of the stream it plays
        /// </summary>
        public WaveformMeter? Stream { get; set; }

        /// <summary>
        /// The points of <see cref="Stream"/> read so far
        /// </summary>
        public long Read { get; set; }

        /// <summary>
        /// The id of the player on the control it is followed as
        /// </summary>
        public string? ControlId { get; set; }

        /// <summary>
        /// Ends the following
        /// </summary>
        public IDisposable? Following { get; set; }

        /// <summary>
        /// The envelope of its track
        /// </summary>
        public PlayerWaveform Waveform { get; } = new PlayerWaveform();
    }

    #endregion
}
