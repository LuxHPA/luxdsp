// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Globalization;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// The queue of a player and what plays of it, with the rules of LMS. It outlives the sessions of the player: a player
/// that comes back finds it where it was, and goes on by itself when it was playing.
/// </summary>
internal sealed class PlayerQueue : IPlayerLink
{
    #region Fields

    /// <summary>
    /// Guards every field
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// Called after each change of what the player shows, outside the lock
    /// </summary>
    private readonly Action _changed;

    /// <summary>
    /// Takes each stage of what is heard, in order and under the lock
    /// </summary>
    private readonly Action<Listening> _listened;

    /// <summary>
    /// The player, as of its last session
    /// </summary>
    private PlayerIdentity _player;

    /// <summary>
    /// The entries in the order they play
    /// </summary>
    private readonly List<QueueEntry> _order = new List<QueueEntry>();

    /// <summary>
    /// The entries in the order they were added, which the shuffle leaves
    /// </summary>
    private readonly List<QueueEntry> _added = new List<QueueEntry>();

    /// <summary>
    /// The index of the current entry in <see cref="_order"/>; 0 in an empty queue
    /// </summary>
    private int _current;

    /// <summary>
    /// The entries created so far, which numbers the next one
    /// </summary>
    private long _created;

    /// <summary>
    /// Changes whenever the entries or their order change, and differs from every version of an earlier run
    /// </summary>
    private string _version = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Whether the queue plays shuffled
    /// </summary>
    private bool _shuffle;

    /// <summary>
    /// The repeat mode
    /// </summary>
    private RepeatMode _repeat;

    /// <summary>
    /// The volume, silent until it is set
    /// </summary>
    private int _volume;

    /// <summary>
    /// Whether the player is muted
    /// </summary>
    private bool _muted;

    /// <summary>
    /// The session of the player; <see langword="null"/> while the player is away
    /// </summary>
    private QueueSession? _session;

    /// <summary>
    /// The start of the current entry the engine has; <see langword="null"/> when it has none
    /// </summary>
    private QueuePlayback? _playing;

    /// <summary>
    /// The start the engine has ready after <see cref="_playing"/>
    /// </summary>
    private QueuePlayback? _next;

    /// <summary>
    /// The starts withdrawn while <see cref="_playing"/> plays: the engine may have gone on to one before the
    /// withdrawal reached it
    /// </summary>
    private readonly List<QueuePlayback> _withdrawn = new List<QueuePlayback>();

    /// <summary>
    /// Whether the player is paused
    /// </summary>
    private bool _paused;

    /// <summary>
    /// Whether the player was playing when it went away
    /// </summary>
    private bool _interrupted;

    /// <summary>
    /// The position in the current entry, from which it plays when the engine does not have it
    /// </summary>
    private PlayingPosition _position = new PlayingPosition(0, false);

    /// <summary>
    /// The position in the current entry the player last told, in seconds: behind <see cref="_position"/> by the time
    /// the player has been out of reach
    /// </summary>
    private double _heard;

    /// <summary>
    /// The listening of the current entry, which outlives the session of the player; <see langword="null"/> before it
    /// is heard
    /// </summary>
    private QueueListening? _listening;

    /// <summary>
    /// The tracks that failed one after the other since the last one heard or the last command to play
    /// </summary>
    private int _errors;

    /// <summary>
    /// The last track that failed; <see langword="null"/> before the first failure
    /// </summary>
    private FailedTrack? _failed;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates an empty queue
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="changed">Called after each change of what the player shows, outside the lock of the queue</param>
    /// <param name="listened">Takes each stage of what is heard, in order: it must not wait</param>
    public PlayerQueue(PlayerIdentity player, Action changed, Action<Listening> listened)
    {
        this._player = player;
        this._changed = changed;
        this._listened = listened;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Opens a session of the player: it takes the volume at once, and what was playing goes on
    /// </summary>
    /// <param name="player">The player, with the name it has now</param>
    /// <returns>The session</returns>
    public QueueSession Connect(PlayerIdentity player)
    {
        QueueSession session = new QueueSession(this);
        lock (this._gate)
        {
            this.Leave();
            this._player = player;
            this._session = session;
            session.SetVolume(this._volume, this._muted);
            if (this._interrupted)
                this.PlayFrom(this._position.Told);
        }
        this._changed();
        return session;
    }

    /// <summary>
    /// The engine closed a session: the queue stays, at the last position heard
    /// </summary>
    /// <param name="session">The session</param>
    public void Disconnect(QueueSession session)
    {
        lock (this._gate)
        {
            if (this._session != session)
                return;

            this.Leave();
        }
        this._changed();
    }

    /// <summary>
    /// Carries out a command
    /// </summary>
    /// <param name="command">The command</param>
    /// <exception cref="ControlException">
    /// The player is away or the queue has no such item: <see cref="ControlErrorKind.NotFound"/>; the queue does not
    /// take the command: <see cref="ControlErrorKind.NotSupported"/>
    /// </exception>
    public void Execute(PlayerCommand command)
    {
        lock (this._gate)
        {
            QueueSession session = this.Present();
            switch (command)
            {
                case PlayerCommand.Play:
                    if (this._paused && this._playing is not null)
                    {
                        session.Resume();
                        this._paused = false;
                        this._position = new PlayingPosition(this._position.Told, true);
                        if (this._listening?.Stage == ListeningStage.Paused)
                            this.Tell(ListeningStage.Progress, this._position.Told);
                    }
                    else if (this._playing is null && this._order.Count > 0)
                    {
                        this._errors = 0;
                        this._paused = false;
                        this.Seek(this._position.Told);
                    }
                    break;
                case PlayerCommand.Pause:
                    if (this.State == PlayState.Playing)
                    {
                        session.Pause();
                        this._paused = true;
                        this._position = new PlayingPosition(
                            this._position.Now(this.Current?.Track.Track.Duration), false);
                    }
                    else if (this.State == PlayState.Loading)
                    {
                        // The engine cannot hold a track that has not started, and its server may be away for long
                        this.HoldAt(this._position.Told);
                        this._paused = true;
                    }
                    if (this._listening?.IsHeard == true)
                        this.Tell(ListeningStage.Paused, this._position.Told);
                    break;
                case PlayerCommand.Stop:
                    this.Stop();
                    break;
                case PlayerCommand.Next:
                    if (this.State != PlayState.Stopped)
                        this.Skip();
                    else if (this._order.Count > 0)
                        this.Jump((this._current + 1) % this._order.Count);
                    break;
                case PlayerCommand.Previous:
                    if (this._order.Count == 1 && this._paused)
                        this.HoldAt(0);
                    else if (this._order.Count > 0)
                        this.Jump((this._current + this._order.Count - 1) % this._order.Count);
                    break;
                case PlayerCommand.Seek seek:
                    double seconds = this.Current?.Track.Track.Duration > 0 ? Math.Max(0, seek.Seconds) : 0;
                    if (this._paused)
                        this.HoldAt(seconds);
                    else if (this._playing is not null)
                        this.Seek(seconds);
                    break;
                case PlayerCommand.PlayFromQueue from:
                    int index = this._order.FindIndex(entry => entry.Id == from.ItemId);
                    if (index < 0)
                        throw new ControlException(ControlErrorKind.NotFound, $"unknown queue item {from.ItemId}");
                    this.Jump(index);
                    break;
                case PlayerCommand.MoveInQueue move:
                    this.Move(move.From, move.To);
                    break;
                case PlayerCommand.RemoveFromQueue remove:
                    this.Remove(remove.Index);
                    break;
                case PlayerCommand.ClearQueue:
                    if (this.Current is QueueEntry kept)
                    {
                        this._order.RemoveAll(entry => entry != kept);
                        this._added.RemoveAll(entry => entry != kept);
                        this.ItemsChanged(kept);
                    }
                    break;
                case PlayerCommand.SetShuffle shuffle:
                    this._shuffle = shuffle.On;
                    this.Arrange(this.Current);
                    break;
                case PlayerCommand.SetRepeat repeat:
                    // As in LMS, a track the engine already has ready still plays
                    this._repeat = repeat.Mode;
                    this.SendNext();
                    break;
                case PlayerCommand.SetVolume volume:
                    this.SetVolume(QueueControl.VolumeCurve.VolumeOf(volume.Value));
                    break;
                case PlayerCommand.StepVolume step:
                    // As in LMS, the steps of a muted player start from silence
                    this.SetVolume((this._muted ? 0 : this._volume) + step.Steps);
                    break;
                case PlayerCommand.SetMute mute:
                    this._muted = mute.Muted;
                    session.SetVolume(this._volume, this._muted);
                    break;
                default:
                    throw new ControlException(
                        ControlErrorKind.NotSupported, $"the queue does not take {command.GetType().Name}");
            }
        }
        this._changed();
    }

    /// <summary>
    /// Replaces the queue and plays it; a shuffled one from the track asked for, or from any
    /// </summary>
    /// <param name="tracks">The tracks; none leaves the queue empty</param>
    /// <param name="from">The index of the track that plays first</param>
    /// <param name="shuffled">Whether to turn the shuffle on, which otherwise stays as it is</param>
    /// <exception cref="ControlException">The player is away: <see cref="ControlErrorKind.NotFound"/></exception>
    public void Load(IReadOnlyList<QueueTrack> tracks, int? from, bool shuffled)
    {
        lock (this._gate)
        {
            this.Present();
            this.Stop();
            this._shuffle |= shuffled;
            this._added.Clear();
            this._added.AddRange(this.EntriesOf(tracks));
            // As in LMS, an index outside the tracks goes around them
            this.Arrange(from is int index && tracks.Count > 0
                ? this._added[(index % tracks.Count + tracks.Count) % tracks.Count]
                : null);
            if (tracks.Count > 0)
                this.Jump(this._current);
        }
        this._changed();
    }

    /// <summary>
    /// Adds tracks at the end of the queue; as in LMS, a shuffled queue is shuffled again behind the current track
    /// </summary>
    /// <param name="tracks">The tracks</param>
    /// <exception cref="ControlException">The player is away: <see cref="ControlErrorKind.NotFound"/></exception>
    public void Add(IReadOnlyList<QueueTrack> tracks)
    {
        lock (this._gate)
        {
            this.Present();
            QueueEntry? current = this.Current;
            this._added.AddRange(this.EntriesOf(tracks));
            this.Arrange(current);
        }
        this._changed();
    }

    /// <summary>
    /// Adds tracks after the current one, in their order also in a shuffled queue
    /// </summary>
    /// <param name="tracks">The tracks</param>
    /// <exception cref="ControlException">The player is away: <see cref="ControlErrorKind.NotFound"/></exception>
    public void Insert(IReadOnlyList<QueueTrack> tracks)
    {
        lock (this._gate)
        {
            this.Present();
            QueueEntry? current = this.Current;
            int next = current is null ? 0 : this._current + 1;
            List<QueueEntry> entries = this.EntriesOf(tracks);
            this._order.InsertRange(next, entries);
            this._added.InsertRange(this._shuffle ? this._added.Count : next, entries);
            this.ItemsChanged(current);
        }
        this._changed();
    }

    /// <summary>
    /// Marks the entries of a track as favorites or not
    /// </summary>
    /// <param name="trackRef">The reference of the track</param>
    /// <param name="favorite">Whether the track is among the favorites</param>
    public void TakeFavorite(string trackRef, bool favorite)
    {
        bool shown;
        lock (this._gate)
        {
            shown = this.Current?.Track.Track.Ref == trackRef && this.Current.Favorite != favorite;
            foreach (QueueEntry entry in this._added.Where(entry => entry.Track.Track.Ref == trackRef))
                entry.Favorite = favorite;
        }
        if (shown)
            this._changed();
    }

    /// <summary>
    /// Takes what the engine reports of a start
    /// </summary>
    /// <param name="playback">The start</param>
    /// <param name="kind">What happened</param>
    /// <param name="report">The times of the track, from the position it started from</param>
    public void Take(QueuePlayback playback, SessionEventKind kind, in PlaybackReport report)
    {
        double position = playback.Start.TotalSeconds + report.ElapsedMs / 1000.0;
        lock (this._gate)
        {
            // A track without audio ends without a start, and the end of a track another one follows is not reported:
            // what the engine reports of the next one tells that its turn has come
            if (playback == this._next
                && kind is SessionEventKind.Started or SessionEventKind.TrackEnded or SessionEventKind.Failed)
                this.Advance();

            switch (kind)
            {
                case SessionEventKind.Started or SessionEventKind.Failed when this._withdrawn.Contains(playback):
                    // The engine went on to a track already withdrawn: the one that belongs there takes its place
                    if (this._playing?.Heard == true)
                    {
                        this.EndListening(true);
                        this.GoOn();
                    }
                    else
                        this.PlayFrom(0);
                    break;
                case SessionEventKind.Started:
                    if (playback != this._playing)
                        return;

                    this._withdrawn.Clear();
                    playback.Heard = true;
                    this._errors = 0;
                    this._position = new PlayingPosition(position, !this._paused);
                    this._heard = position;
                    if (this._listening is null)
                    {
                        this._listening = new QueueListening();
                        this.Tell(ListeningStage.Started, position);
                    }
                    this._listening.Take(playback, 0);
                    if (!this._listening.IsHeard && !this._paused)
                        this.Tell(ListeningStage.Progress, position);
                    this.SendNext();
                    break;
                case SessionEventKind.SourceComplete:
                    playback.Read = true;
                    this.SendNext();
                    return;
                case SessionEventKind.TrackEnded:
                    if (playback != this._playing)
                        return;

                    // One read before its turn came is not followed yet
                    this.SendNext();
                    if (this._next is null)
                    {
                        // The engine has nothing left, unless it went on to a track withdrawn too late
                        this.EndListening(true);
                        if (this._withdrawn.Count == 0)
                            this._playing = null;
                        this.Stop();
                    }
                    else
                    {
                        this.Advance();
                        // The pause found nothing to hold: the engine would play the next track
                        if (this._paused)
                            this.HoldAt(0);
                    }
                    break;
                case SessionEventKind.Failed:
                    if (playback != this._playing)
                        return;

                    this._errors++;
                    this._failed = new FailedTrack((this._failed?.Id ?? 0) + 1, playback.Entry.Track.Track.Title);
                    if (this._paused)
                        this.Stop();
                    else
                        this.GoOn();
                    break;
                default:
                    if (playback == this._playing && playback.Heard)
                    {
                        this._position = new PlayingPosition(position, !this._paused);
                        this._heard = playback.Start.TotalSeconds + report.HeardMs / 1000.0;
                        if (this._listening?.Take(playback, report.HeardMs / 1000.0) == true)
                            this.Tell(ListeningStage.Progress, this._heard);
                    }
                    return;
            }
        }
        this._changed();
    }

    /// <summary>
    /// What the player shows now
    /// </summary>
    /// <returns>The snapshot</returns>
    public PlayerSnapshot Snapshot()
    {
        lock (this._gate)
        {
            VolumeCurve curve = QueueControl.VolumeCurve;
            Track? track = this.Current?.Track.Track;
            double position = this._position.Now(track?.Duration);
            bool hasNext = this._current < this._order.Count - 1;
            ControlPlayer player = new ControlPlayer(
                this._player.Id,
                this._player.Name,
                this.State,
                track is null
                    ? PlayerCommands.None
                    : QueueRules.Commands(this.State, hasNext, this._repeat, track.Duration > 0),
                this._shuffle,
                this._repeat,
                RadioState.Unavailable,
                new PlayerVolume(VolumeKind.Absolute, curve.LevelOf(this._volume), curve.Levels, this._muted));
            NowPlaying? nowPlaying = track is null
                ? null
                : new NowPlaying(
                    track.Title,
                    track.Artist,
                    track.Album,
                    track.Duration,
                    position,
                    track.ImageKey,
                    null,
                    this.Current!.Favorite,
                    track.Ref,
                    track.AlbumRef,
                    track.ArtistRef,
                    track.StartsRadio);
            double? remaining = track is null
                ? null
                : QueueRules.Remaining(
                    track.Duration,
                    position,
                    this._order.Skip(this._current + 1).Select(entry => entry.Track.Track.Duration));
            int? current = track is null ? null : this._current;
            return new PlayerSnapshot(
                player,
                nowPlaying,
                new QueueSummary(this._order.Count, current, remaining, this._version),
                this._failed);
        }
    }

    /// <summary>
    /// A page of the queue, in the order it plays
    /// </summary>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <returns>The page</returns>
    public QueuePage Page(int offset, int count)
    {
        lock (this._gate)
        {
            List<QueueItem> items = new List<QueueItem>();
            foreach (QueueEntry entry in this._order.Skip(offset).Take(count))
            {
                Track track = entry.Track.Track;
                items.Add(new QueueItem(
                    entry.Id,
                    track.Title,
                    track.Artist,
                    track.Album,
                    track.Duration,
                    track.ImageKey,
                    track.Ref,
                    track.AlbumRef,
                    track.ArtistRef,
                    track.StartsRadio));
            }
            return new QueuePage(offset, this._order.Count, this._version, items);
        }
    }

    /// <inheritdoc/>
    public int? Send(int volume)
    {
        lock (this._gate)
            this.SetVolume(volume);
        this._changed();
        return volume;
    }

    /// <summary>
    /// Lets go of the player, whose queue stays
    /// </summary>
    public void Dispose()
    {
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The session of the player
    /// </summary>
    /// <returns>The session</returns>
    /// <exception cref="ControlException">The player is away: <see cref="ControlErrorKind.NotFound"/></exception>
    private QueueSession Present() =>
        this._session ?? throw new ControlException(ControlErrorKind.NotFound, $"unknown player {this._player.Id}");

    /// <summary>
    /// The player goes away, and what it was hearing ends until it comes back to it: a paused or stopped one stays so,
    /// and one that plays goes on at its next session
    /// </summary>
    private void Leave()
    {
        if (this._session is null)
            return;

        this._interrupted = this.State is PlayState.Playing or PlayState.Loading;
        this.TellEnd();
        if (this._playing?.Heard == true)
            this._position = new PlayingPosition(this._heard, false);
        this._session = null;
        this._playing = null;
        this._next = null;
        this._withdrawn.Clear();
    }

    /// <summary>
    /// Stops at the start of the current entry
    /// </summary>
    private void Stop()
    {
        this.EndListening(false);
        this.HoldAt(0);
        this._paused = false;
    }

    /// <summary>
    /// Takes everything from the engine, with the current entry held at a position
    /// </summary>
    /// <param name="seconds">The position in seconds</param>
    private void HoldAt(double seconds)
    {
        if (this._playing is not null)
            this._session?.Stop();
        this._playing = null;
        this._next = null;
        this._withdrawn.Clear();
        this._position = new PlayingPosition(seconds, false);
    }

    /// <summary>
    /// Plays the current entry from a position; a station, which has no duration, from what it sends now
    /// </summary>
    /// <param name="seconds">The position in seconds</param>
    private void PlayFrom(double seconds)
    {
        if (!(this._order[this._current].Track.Track.Duration > 0))
            seconds = 0;
        this.HoldAt(seconds);
        this._paused = false;
        this._playing = new QueuePlayback(this._order[this._current], TimeSpan.FromSeconds(seconds));
        this._session?.Start(this._playing);
    }

    /// <summary>
    /// Plays the current entry from a position; from its end on, the queue goes on as when the entry ends by itself
    /// </summary>
    /// <param name="seconds">The position in seconds</param>
    private void Seek(double seconds)
    {
        if (this.Current?.Track.Track.Duration is double duration and > 0 && seconds >= duration)
        {
            this._errors = 0;
            this.GoOn();
        }
        else
        {
            this.PlayFrom(seconds);
        }
    }

    /// <summary>
    /// Plays an entry
    /// </summary>
    /// <param name="index">Its index in the order</param>
    private void Jump(int index)
    {
        this.EndListening(false);
        this._errors = 0;
        this._current = index;
        this.PlayFrom(0);
    }

    /// <summary>
    /// Goes to the next entry; from the last one, to the first
    /// </summary>
    private void Skip()
    {
        this._errors = 0;
        this.Jump(this.Following() ?? 0);
    }

    /// <summary>
    /// The entry that follows the current one by itself, as <c>nextsong</c> of LMS picks it: the same one with repeat
    /// one, until it fails twice in a row, and none once every entry failed in a row
    /// </summary>
    /// <returns>Its index in the order; <see langword="null"/> when the queue ends</returns>
    private int? Following()
    {
        int count = this._order.Count;
        if (this._repeat == RepeatMode.One && this._errors < 2)
            return this._current;
        if (this._errors > count || (this._errors >= 2 && count == 1))
            return null;
        if (this._current + 1 < count)
            return this._current + 1;
        return this._repeat == RepeatMode.Off ? null : 0;
    }

    /// <summary>
    /// Plays the entry that follows the current one at once, or holds it in pause; stops when the queue ends
    /// </summary>
    private void GoOn()
    {
        this.EndListening(false);
        if (this.Following() is int index)
        {
            this._current = index;
            if (this._paused)
                this.HoldAt(0);
            else
                this.PlayFrom(0);
        }
        else
        {
            this.Stop();
        }
    }

    /// <summary>
    /// Gives the engine the entry that follows the current one, for it to play without a gap, once the current one is
    /// read and unless the engine has one ready
    /// </summary>
    private void SendNext()
    {
        if (this._playing?.Read == true && this._next is null && this.Following() is int index)
        {
            this._next = new QueuePlayback(this._order[index], TimeSpan.Zero);
            this._session?.Start(this._next);
        }
    }

    /// <summary>
    /// The entry the engine had ready becomes the current one
    /// </summary>
    private void Advance()
    {
        this.EndListening(true);
        this._playing = this._next;
        this._next = null;
        this._current = this._order.IndexOf(this._playing!.Entry);
        this._position = new PlayingPosition(0, false);
    }

    /// <summary>
    /// The current entry is no longer heard
    /// </summary>
    /// <param name="finished">
    /// Whether it was heard up to its end, which the last time the player told comes before
    /// </param>
    private void EndListening(bool finished)
    {
        if (this._listening is null)
            return;

        if (finished && this._playing is QueuePlayback last && last.Entry.Track.Track.Duration is double duration)
        {
            this._listening.Take(last, duration - last.Start.TotalSeconds);
            this._heard = duration;
        }
        this.TellEnd();
        this._listening = null;
    }

    /// <summary>
    /// Tells that the current entry is no longer heard, once
    /// </summary>
    private void TellEnd()
    {
        if (this._listening is not null && this._listening.Stage != ListeningStage.Ended)
            this.Tell(ListeningStage.Ended, this._heard);
    }

    /// <summary>
    /// Tells a stage of the listening of the current entry
    /// </summary>
    /// <param name="stage">The stage</param>
    /// <param name="position">The position in the track, in seconds</param>
    private void Tell(ListeningStage stage, double position)
    {
        QueueListening listening = this._listening!;
        listening.Stage = stage;
        this._listened(new Listening(
            this._player.Id,
            this._order[this._current].Track.Track,
            stage,
            listening.StartedAt,
            position,
            listening.Listened));
    }

    /// <summary>
    /// Sets the volume, which ends the mute as in LMS
    /// </summary>
    /// <param name="volume">The volume; outside 0 to 100, the nearest of the two</param>
    private void SetVolume(int volume)
    {
        this._volume = Math.Clamp(volume, 0, VolumeCurve.MaxVolume);
        this._muted = false;
        this._session?.SetVolume(this._volume, false);
    }

    /// <summary>
    /// The entries of tracks, with ids of their own
    /// </summary>
    /// <param name="tracks">The tracks</param>
    /// <returns>The entries</returns>
    private List<QueueEntry> EntriesOf(IReadOnlyList<QueueTrack> tracks)
    {
        return tracks
            .Select(track => new QueueEntry((++this._created).ToString(CultureInfo.InvariantCulture), track))
            .ToList();
    }

    /// <summary>
    /// Moves an entry; as in LMS, indexes outside the queue move nothing
    /// </summary>
    /// <param name="from">Its index in the order</param>
    /// <param name="to">The index it moves to</param>
    private void Move(int from, int to)
    {
        int count = this._order.Count;
        if (from < 0 || from >= count || to < 0 || to >= count)
            return;

        QueueEntry? current = this.Current;
        QueueEntry moved = this._order[from];
        this._order.RemoveAt(from);
        this._order.Insert(to, moved);
        if (!this._shuffle)
        {
            this._added.Clear();
            this._added.AddRange(this._order);
        }
        this.ItemsChanged(current);
    }

    /// <summary>
    /// Removes an entry. The one after it takes the place of the current one, and plays when that was playing, or waits
    /// at its start when that was paused; as in LMS, an index outside the queue removes nothing.
    /// </summary>
    /// <param name="index">Its index in the order</param>
    private void Remove(int index)
    {
        if (index < 0 || index >= this._order.Count)
            return;

        QueueEntry removed = this._order[index];
        QueueEntry? current = this.Current;
        PlayState state = this.State;
        if (removed == current)
            this.Stop();
        this._order.RemoveAt(index);
        this._added.Remove(removed);
        if (removed != current)
        {
            this.ItemsChanged(current);
            return;
        }

        this.ItemsChanged(this._order.ElementAtOrDefault(index) ?? this._order.LastOrDefault());
        if (this._order.Count == 0)
            return;

        if (state is PlayState.Playing or PlayState.Loading)
            this.Jump(this._current);
        else
            this._paused = state == PlayState.Paused;
    }

    /// <summary>
    /// Puts the entries in the order they were added or, shuffled, in a new one that begins with the current entry
    /// </summary>
    /// <param name="current">
    /// The entry that stays or becomes the current one; <see langword="null"/> for the first
    /// </param>
    private void Arrange(QueueEntry? current)
    {
        this._order.Clear();
        this._order.AddRange(this._added);
        if (this._shuffle)
        {
            // As balancedShuffle of LMS: the tracks of each artist spread evenly over the queue, from a random point
            // and each a little off its place
            Dictionary<QueueEntry, double> places = new Dictionary<QueueEntry, double>();
            foreach (IGrouping<string?, QueueEntry> artist in this._added.GroupBy(entry => entry.Track.Track.Artist))
            {
                QueueEntry[] entries = artist.ToArray();
                Random.Shared.Shuffle(entries);
                double step = (double)this._added.Count / entries.Length;
                double first = Random.Shared.NextDouble() * step;
                for (int index = 0; index < entries.Length; index++)
                {
                    double off = (Random.Shared.NextDouble() - 0.5) * entries.Length / 5;
                    places[entries[index]] = first + index * step + off;
                }
            }
            this._order.Sort((left, right) => places[left].CompareTo(places[right]));

            if (current is not null)
            {
                this._order[this._order.IndexOf(current)] = this._order[0];
                this._order[0] = current;
            }
        }
        this.ItemsChanged(current);
    }

    /// <summary>
    /// The entries or their order changed: the queue has another version, the current entry its index, and the engine
    /// the entry that follows now instead of the one it had ready
    /// </summary>
    /// <param name="current">The current entry; <see langword="null"/> for the first</param>
    private void ItemsChanged(QueueEntry? current)
    {
        this._version = Guid.NewGuid().ToString("N");
        this._current = current is null ? 0 : this._order.IndexOf(current);
        if (this._next is not null)
        {
            if (this.Following() is int index && this._order[index] == this._next.Entry)
                return;

            this._withdrawn.Add(this._next);
            this._next = null;
            this._session?.Withdraw();
        }
        this.SendNext();
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public Watch<string?> Failure { get; } = new Watch<string?>(null);

    /// <summary>
    /// The player as the control lists it; <see langword="null"/> while it is away
    /// </summary>
    public PlayerEntry? Listed
    {
        get
        {
            lock (this._gate)
            {
                bool plays = this.State is PlayState.Playing or PlayState.Loading;
                return this._session is null
                    ? null
                    : new PlayerEntry(this._player.Id, this._player.Name, plays, this._player.Id);
            }
        }
    }

    /// <summary>
    /// Serializes the plays of the player, so that the last one asked for wins however long the others take to find
    /// their tracks
    /// </summary>
    public SemaphoreSlim Plays { get; } = new SemaphoreSlim(1);

    /// <summary>
    /// The tracks in the order they play
    /// </summary>
    public IReadOnlyList<Track> Tracks
    {
        get
        {
            lock (this._gate)
                return [.. this._order.Select(entry => entry.Track.Track)];
        }
    }

    /// <summary>
    /// The current track; <see langword="null"/> in an empty queue
    /// </summary>
    public QueueTrack? CurrentTrack
    {
        get
        {
            lock (this._gate)
                return this.Current?.Track;
        }
    }

    /// <summary>
    /// The current entry; <see langword="null"/> in an empty queue
    /// </summary>
    private QueueEntry? Current => this._order.Count > 0 ? this._order[this._current] : null;

    /// <summary>
    /// What the player does
    /// </summary>
    private PlayState State
    {
        get
        {
            if (this._paused)
                return PlayState.Paused;
            if (this._playing is null)
                return PlayState.Stopped;
            return this._playing.Heard ? PlayState.Playing : PlayState.Loading;
        }
    }

    #endregion
}
