using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The result of the <c>status</c> query of a player: its state, the current track and the requested range of the
/// queue. LMS leaves out the fields that do not apply.
/// </summary>
public sealed record LmsPlayerStatus
{
    /// <summary>
    /// The name of the player
    /// </summary>
    [JsonPropertyName("player_name")]
    public string? PlayerName { get; init; }

    /// <summary>
    /// Whether the player is connected
    /// </summary>
    [JsonPropertyName("player_connected")]
    public bool? PlayerConnected { get; init; }

    /// <summary>
    /// Address and port of the player, while it is connected
    /// </summary>
    [JsonPropertyName("player_ip")]
    public string? PlayerIp { get; init; }

    /// <summary>
    /// Whether the player is on
    /// </summary>
    [JsonPropertyName("power")]
    public bool? Power { get; init; }

    /// <summary>
    /// Whether a library scan is running
    /// </summary>
    [JsonPropertyName("rescan")]
    public bool? Rescan { get; init; }

    /// <summary>
    /// Playing, paused or stopped
    /// </summary>
    [JsonPropertyName("mode")]
    public LmsPlayMode? Mode { get; init; }

    /// <summary>
    /// Whether the player is playing but its audio has not started yet
    /// </summary>
    [JsonPropertyName("waitingToPlay")]
    public bool? WaitingToPlay { get; init; }

    /// <summary>
    /// Whether the current track is a stream or a track of an online service
    /// </summary>
    [JsonPropertyName("remote")]
    public bool? Remote { get; init; }

    /// <summary>
    /// The title of the current stream
    /// </summary>
    [JsonPropertyName("current_title")]
    public string? CurrentTitle { get; init; }

    /// <summary>
    /// Position in the current track, in seconds, when the status was taken
    /// </summary>
    [JsonPropertyName("time")]
    public double? Time { get; init; }

    /// <summary>
    /// Duration of the current track, in seconds, when it has one
    /// </summary>
    [JsonPropertyName("duration")]
    public double? Duration { get; init; }

    /// <summary>
    /// Whether the current track can be sought
    /// </summary>
    [JsonPropertyName("can_seek")]
    public bool? CanSeek { get; init; }

    /// <summary>
    /// The replay gain applied to the current track, in dB
    /// </summary>
    [JsonPropertyName("replay_gain")]
    public double? ReplayGain { get; init; }

    /// <summary>
    /// Whether the current track is transcoded
    /// </summary>
    [JsonPropertyName("is_transcoded")]
    public bool? IsTranscoded { get; init; }

    /// <summary>
    /// The id of the player that leads the sync group of this one
    /// </summary>
    [JsonPropertyName("sync_master")]
    public string? SyncMaster { get; init; }

    /// <summary>
    /// The ids of the other players of the sync group, separated by commas
    /// </summary>
    [JsonPropertyName("sync_slaves")]
    public string? SyncSlaves { get; init; }

    /// <summary>
    /// The volume, 0 to 100; negative while muted
    /// </summary>
    [JsonPropertyName("mixer volume")]
    public double? MixerVolume { get; init; }

    /// <summary>
    /// The repeat mode
    /// </summary>
    [JsonPropertyName("playlist repeat")]
    public LmsRepeat? Repeat { get; init; }

    /// <summary>
    /// The shuffle mode
    /// </summary>
    [JsonPropertyName("playlist shuffle")]
    public LmsShuffle? Shuffle { get; init; }

    /// <summary>
    /// Sequence number of the player state, when the player keeps one
    /// </summary>
    [JsonPropertyName("seq_no")]
    public string? SequenceNumber { get; init; }

    /// <summary>
    /// The id of the saved playlist the queue was loaded from
    /// </summary>
    [JsonPropertyName("playlist_id")]
    public string? PlaylistId { get; init; }

    /// <summary>
    /// The name of the saved playlist the queue was loaded from
    /// </summary>
    [JsonPropertyName("playlist_name")]
    public string? PlaylistName { get; init; }

    /// <summary>
    /// Whether the queue changed since it was loaded from <see cref="PlaylistName"/>
    /// </summary>
    [JsonPropertyName("playlist_modified")]
    public bool? PlaylistModified { get; init; }

    /// <summary>
    /// Index of the current track in the queue, when the queue is not empty
    /// </summary>
    [JsonPropertyName("playlist_cur_index")]
    public int? PlaylistCurrentIndex { get; init; }

    /// <summary>
    /// Time of the last change of the queue, when the queue is not empty
    /// </summary>
    [JsonPropertyName("playlist_timestamp")]
    public double? PlaylistTimestamp { get; init; }

    /// <summary>
    /// Number of tracks in the queue
    /// </summary>
    [JsonPropertyName("playlist_tracks")]
    public int? PlaylistTracks { get; init; }

    /// <summary>
    /// Total duration of the queue, in seconds: only with the tags <c>DD</c>
    /// </summary>
    [JsonPropertyName("playlist duration")]
    public double? PlaylistDuration { get; init; }

    /// <summary>
    /// Whether the volume is applied by the player: <c>playerpref digitalVolumeControl</c>
    /// </summary>
    [JsonPropertyName("digital_volume_control")]
    public bool? DigitalVolumeControl { get; init; }

    /// <summary>
    /// Whether the volume of the player can be changed
    /// </summary>
    [JsonPropertyName("use_volume_control")]
    public bool? UseVolumeControl { get; init; }

    /// <summary>
    /// The tracks of the requested range of the queue
    /// </summary>
    [JsonPropertyName("playlist_loop")]
    public IReadOnlyList<LmsTrack>? Playlist { get; init; }

    /// <summary>
    /// The metadata of the current stream
    /// </summary>
    [JsonPropertyName("remoteMeta")]
    public LmsTrack? RemoteMeta { get; init; }
}
