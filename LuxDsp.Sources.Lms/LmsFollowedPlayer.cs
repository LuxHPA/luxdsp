// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Diagnostics;
using System.Globalization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// What <see cref="LmsPlayerControl"/> knows of a followed player: its last status, the time it came, its whole queue
/// as of the last <c>playlist_timestamp</c>, the source of Don't Stop The Music and whether the current track is a
/// favorite. The control guards it with its lock.
/// </summary>
internal sealed class LmsFollowedPlayer
{
    #region Fields

    /// <summary>
    /// The id of the player
    /// </summary>
    private readonly string _id;

    /// <summary>
    /// The <see cref="Stopwatch"/> timestamp <see cref="Status"/> came at
    /// </summary>
    private long _receivedAt;

    /// <summary>
    /// The whole queue, as of <see cref="QueueVersion"/>
    /// </summary>
    private IReadOnlyList<QueueItem> _queue = Array.Empty<QueueItem>();

    #endregion

    #region Constructor

    /// <summary>
    /// Starts with nothing known of the player
    /// </summary>
    /// <param name="id">The id of the player</param>
    public LmsFollowedPlayer(string id)
    {
        this._id = id;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The version of the queue <paramref name="status"/> tells: its <c>playlist_timestamp</c>
    /// </summary>
    /// <param name="status">A status of the player</param>
    /// <returns>The <c>playlist_timestamp</c> as text, empty when the status has none</returns>
    public static string QueueVersionOf(LmsPlayerStatus status)
    {
        return status.PlaylistTimestamp.HasValue ? status.PlaylistTimestamp.Value.ToString("R", CultureInfo.InvariantCulture) : "";
    }

    /// <summary>
    /// <paramref name="track"/> of a queue in the common model, its id the index in the queue
    /// </summary>
    /// <param name="track">A track of a status</param>
    /// <returns>The item of the queue</returns>
    public static QueueItem QueueItemOf(LmsTrack track)
    {
        return new QueueItem(
            (track.PlaylistIndex ?? 0).ToString(CultureInfo.InvariantCulture),
            track.Title ?? track.Url ?? "",
            track.Artist ?? track.AlbumArtist,
            track.Album,
            track.Duration,
            LmsImageKey.Of(track),
            LmsLibraryRef.TrackTermOf(track),
            LmsLibraryRef.TermOf(LmsLibraryRef.Album, track.AlbumId),
            LmsLibraryRef.TermOf(LmsLibraryRef.Artist, track.ArtistId));
    }

    /// <summary>
    /// Takes a status of the player
    /// </summary>
    /// <param name="status">The status</param>
    public void Take(LmsPlayerStatus status)
    {
        this.Status = status;
        this._receivedAt = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Takes the whole queue read at <paramref name="version"/>
    /// </summary>
    /// <param name="version">The <c>playlist_timestamp</c> the queue was read at</param>
    /// <param name="queue">The whole queue</param>
    public void TakeQueue(string version, IReadOnlyList<QueueItem> queue)
    {
        this.QueueVersion = version;
        this._queue = queue;
    }

    /// <summary>
    /// Takes whether the track of <paramref name="trackKey"/> is a favorite
    /// </summary>
    /// <param name="trackKey">The favorite key of the track</param>
    /// <param name="favorite">Whether it is a favorite, <see langword="null"/> when unknown</param>
    public void TakeFavorite(string? trackKey, bool? favorite)
    {
        this.FavoriteTrack = trackKey;
        this.Favorite = favorite;
    }

    /// <summary>
    /// A page of the queue, when the whole queue is current
    /// </summary>
    /// <param name="offset">The index of the first item of the page</param>
    /// <param name="count">The items of the page at most</param>
    /// <returns>The page, <see langword="null"/> when the queue read is older than the status</returns>
    public QueuePage? Queue(int offset, int count)
    {
        if (this.QueueVersion is null || this.QueueVersion != this.StatusQueueVersion)
            return null;

        return new QueuePage(offset, this._queue.Count, this.QueueVersion, this._queue.Skip(offset).Take(count).ToList());
    }

    /// <summary>
    /// The snapshot of the player now, with the position moved on by the time since the status came
    /// </summary>
    /// <returns>The snapshot, <see langword="null"/> before the first status</returns>
    public PlayerSnapshot? Snapshot()
    {
        LmsPlayerStatus? status = this.Status;
        if (status is null)
            return null;

        bool playing = status.Mode == LmsPlayMode.Play && status.WaitingToPlay != true;
        LmsTrack? track = this.Track;
        double? duration = status.Duration > 0 ? status.Duration : track?.Duration;
        double? position = null;
        if (status.Time.HasValue)
        {
            position = Math.Max(0, status.Time.Value + (playing ? Stopwatch.GetElapsedTime(this._receivedAt).TotalSeconds : 0));
            if (duration.HasValue)
                position = Math.Min(position.Value, duration.Value);
        }

        // The time left is known only from a queue as recent as the status
        int? current = status.PlaylistCurrentIndex;
        string queueVersion = this.StatusQueueVersion;
        double? remaining = null;
        if (current.HasValue && this.QueueVersion == queueVersion && current.Value < this._queue.Count)
        {
            double following = 0;
            for (int index = current.Value + 1; index < this._queue.Count; index++)
                following += this._queue[index].Duration ?? 0;
            remaining = following + Math.Max(0, (duration ?? 0) - (position ?? 0));
        }

        ControlPlayer player = this.PlayerOf(status, track, current, duration);

        NowPlaying? nowPlaying = null;
        if (track is not null)
        {
            nowPlaying = new NowPlaying(
                track.Title ?? status.CurrentTitle ?? "",
                track.Artist ?? track.AlbumArtist,
                track.Album,
                duration,
                position,
                LmsImageKey.Of(track),
                null,
                this.FavoriteTrack == this.TrackKey ? this.Favorite : null,
                LmsLibraryRef.TrackTermOf(track),
                LmsLibraryRef.TermOf(LmsLibraryRef.Album, track.AlbumId),
                LmsLibraryRef.TermOf(LmsLibraryRef.Artist, track.ArtistId),
                false);
        }

        return new PlayerSnapshot(player, nowPlaying, new QueueSummary(status.PlaylistTracks ?? 0, current, remaining, queueVersion));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The player of <paramref name="status"/>: its state, the commands it takes, shuffle, repeat, radio and volume
    /// </summary>
    /// <param name="status">The last status of the player</param>
    /// <param name="track">The current track, <see langword="null"/> with an empty queue</param>
    /// <param name="current">The index of the current track in the queue</param>
    /// <param name="duration">The duration of the current track</param>
    /// <returns>The player</returns>
    private ControlPlayer PlayerOf(LmsPlayerStatus status, LmsTrack? track, int? current, double? duration)
    {
        PlayState state;
        switch (status.Mode)
        {
            case LmsPlayMode.Play:
                state = status.WaitingToPlay == true ? PlayState.Loading : PlayState.Playing;
                break;
            case LmsPlayMode.Pause:
                state = PlayState.Paused;
                break;
            default:
                state = PlayState.Stopped;
                break;
        }

        // The commands LMS acts on now: play out of play, pause in play, stop out of stop, seek in play or pause; next
        // before the last track, or on it with repeat on, since on the last track with repeat off LMS goes back to the
        // first one
        PlayerCommands commands = PlayerCommands.None;
        if (track is not null)
        {
            commands = (status.Mode == LmsPlayMode.Play ? PlayerCommands.Pause : PlayerCommands.Play) | PlayerCommands.Previous;
            if (status.Mode != LmsPlayMode.Stop)
                commands |= PlayerCommands.Stop;
            if (current < status.PlaylistTracks - 1 || status.Repeat == LmsRepeat.Song || status.Repeat == LmsRepeat.All)
                commands |= PlayerCommands.Next;
            if (status.Mode != LmsPlayMode.Stop && status.CanSeek == true && duration > 0)
                commands |= PlayerCommands.Seek;
        }

        RepeatMode repeat;
        switch (status.Repeat)
        {
            case LmsRepeat.Song:
                repeat = RepeatMode.One;
                break;
            case LmsRepeat.All:
                repeat = RepeatMode.All;
                break;
            default:
                repeat = RepeatMode.Off;
                break;
        }

        RadioState radio;
        if (this.RadioProvider is not null)
        {
            radio = RadioState.On;
        }
        else if (this.RadioSource is not null)
        {
            radio = RadioState.Off;
        }
        else
        {
            radio = RadioState.Unavailable;
        }

        double volume = status.MixerVolume ?? 0;
        PlayerVolume playerVolume = status.UseVolumeControl == false
            ? new PlayerVolume(VolumeKind.Fixed, null, null, false)
            : new PlayerVolume(VolumeKind.Absolute, LmsVolume.SqueezePlay.LevelOf((int)Math.Round(Math.Abs(volume))), LmsVolume.SqueezePlay.Levels, volume < 0);

        return new ControlPlayer(
            this._id,
            status.PlayerName ?? this._id,
            state,
            commands,
            status.Shuffle == LmsShuffle.Songs || status.Shuffle == LmsShuffle.Albums,
            repeat,
            radio,
            playerVolume);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The handles of <see cref="LmsPlayerControl.Follow"/> still open
    /// </summary>
    public int Handles { get; set; }

    /// <summary>
    /// The last status of the player
    /// </summary>
    public LmsPlayerStatus? Status { get; private set; }

    /// <summary>
    /// The version of the whole queue held, the <c>playlist_timestamp</c> it was read at
    /// </summary>
    public string? QueueVersion { get; private set; }

    /// <summary>
    /// The source of Don't Stop The Music, <see langword="null"/> when none is set
    /// </summary>
    public string? RadioProvider { get; set; }

    /// <summary>
    /// The source the radio comes back on with: the last one seen on the player, from LMS or from the saved ones;
    /// <see langword="null"/> when there is none
    /// </summary>
    public string? RadioSource { get; set; }

    /// <summary>
    /// The favorite key of the track <see cref="Favorite"/> was read for
    /// </summary>
    public string? FavoriteTrack { get; private set; }

    /// <summary>
    /// Whether the current track is a favorite, as last read
    /// </summary>
    public bool? Favorite { get; private set; }

    /// <summary>
    /// The current track of <see cref="Status"/>; for a remote stream, the metadata LMS gives with the id and address
    /// of the track
    /// </summary>
    public LmsTrack? Track
    {
        get
        {
            LmsPlayerStatus? status = this.Status;
            if (status is null || (status.PlaylistTracks ?? 0) <= 0 || status.Playlist is null || status.Playlist.Count == 0)
                return null;

            LmsTrack track = status.Playlist[0];
            if (status.Remote == true && status.RemoteMeta is not null)
                return status.RemoteMeta with { Id = track.Id, Url = track.Url };
            return track;
        }
    }

    /// <summary>
    /// The key <c>favorites exists</c> takes for the current track: the id of a track of the library, the address of
    /// any other
    /// </summary>
    public string? TrackKey
    {
        get
        {
            LmsTrack? track = this.Track;
            if (track is null)
                return null;

            // A negative id is a track of an online service, not of the library
            if (!string.IsNullOrEmpty(track.Id) && !track.Id.StartsWith('-'))
                return track.Id;
            if (!string.IsNullOrEmpty(track.Url))
                return track.Url;
            return null;
        }
    }

    /// <summary>
    /// The version the queue should have: the <c>playlist_timestamp</c> of <see cref="Status"/>
    /// </summary>
    public string StatusQueueVersion
    {
        get
        {
            return this.Status is null ? "" : QueueVersionOf(this.Status);
        }
    }

    #endregion
}
