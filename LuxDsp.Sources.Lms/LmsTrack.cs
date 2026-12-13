using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// A track as the queries of LMS describe it: an entry of <c>playlist_loop</c> of <c>status</c> or of
/// <c>playlisttracks_loop</c> of <c>playlists tracks</c>, or the <c>remoteMeta</c> of a stream. <see cref="Id"/> and
/// <see cref="Title"/> are always there; the other fields come with the tag that asks for them.
/// </summary>
public sealed record LmsTrack
{
    /// <summary>
    /// Position of the track in the queue or the playlist
    /// </summary>
    [JsonPropertyName("playlist index")]
    public int? PlaylistIndex { get; init; }

    /// <summary>
    /// The id of the track, negative for tracks that are not in the library
    /// </summary>
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    /// <summary>
    /// The title of the track
    /// </summary>
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    /// <summary>
    /// The artist (tag <c>a</c>)
    /// </summary>
    [JsonPropertyName("artist")]
    public string? Artist { get; init; }

    /// <summary>
    /// The album artist (tag <c>A</c>)
    /// </summary>
    [JsonPropertyName("albumartist")]
    public string? AlbumArtist { get; init; }

    /// <summary>
    /// The album (tag <c>l</c>)
    /// </summary>
    [JsonPropertyName("album")]
    public string? Album { get; init; }

    /// <summary>
    /// The id of the album (tag <c>e</c>)
    /// </summary>
    [JsonPropertyName("album_id")]
    public string? AlbumId { get; init; }

    /// <summary>
    /// The id of the artist (tag <c>s</c>)
    /// </summary>
    [JsonPropertyName("artist_id")]
    public string? ArtistId { get; init; }

    /// <summary>
    /// The duration in seconds (tag <c>d</c>)
    /// </summary>
    [JsonPropertyName("duration")]
    public double? Duration { get; init; }

    /// <summary>
    /// The id of the cover, for <c>/music/&lt;coverid&gt;/cover.jpg</c> (tag <c>c</c>)
    /// </summary>
    [JsonPropertyName("coverid")]
    public string? CoverId { get; init; }

    /// <summary>
    /// Whether the track has a cover of its own (tag <c>j</c>)
    /// </summary>
    [JsonPropertyName("coverart")]
    public bool? CoverArt { get; init; }

    /// <summary>
    /// The address of the cover of a track of an online service (tag <c>K</c>)
    /// </summary>
    [JsonPropertyName("artwork_url")]
    public string? ArtworkUrl { get; init; }

    /// <summary>
    /// The address of the track (tag <c>u</c>)
    /// </summary>
    [JsonPropertyName("url")]
    public string? Url { get; init; }

    /// <summary>
    /// Whether the track is a stream or a track of an online service (tag <c>x</c>)
    /// </summary>
    [JsonPropertyName("remote")]
    public bool? Remote { get; init; }

    /// <summary>
    /// The title of the stream the track comes from (tag <c>N</c>)
    /// </summary>
    [JsonPropertyName("remote_title")]
    public string? RemoteTitle { get; init; }

    /// <summary>
    /// The track number (tag <c>t</c>)
    /// </summary>
    [JsonPropertyName("tracknum")]
    public string? TrackNumber { get; init; }

    /// <summary>
    /// The number of the disc of the track (tag <c>i</c>)
    /// </summary>
    [JsonPropertyName("disc")]
    public string? Disc { get; init; }

    /// <summary>
    /// The number of discs of the album of the track (tag <c>q</c>)
    /// </summary>
    [JsonPropertyName("disccount")]
    public string? DiscCount { get; init; }

    /// <summary>
    /// The year (tag <c>y</c>)
    /// </summary>
    [JsonPropertyName("year")]
    public string? Year { get; init; }

    /// <summary>
    /// The genre (tag <c>g</c>)
    /// </summary>
    [JsonPropertyName("genre")]
    public string? Genre { get; init; }

    /// <summary>
    /// The format of the file, such as <c>flc</c> (tag <c>o</c>)
    /// </summary>
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    /// <summary>
    /// The bit rate as LMS prints it, such as <c>1411kbps</c> (tag <c>r</c>)
    /// </summary>
    [JsonPropertyName("bitrate")]
    public string? Bitrate { get; init; }

    /// <summary>
    /// The sample rate in Hz (tag <c>T</c>)
    /// </summary>
    [JsonPropertyName("samplerate")]
    public int? SampleRate { get; init; }

    /// <summary>
    /// The bits per sample (tag <c>I</c>)
    /// </summary>
    [JsonPropertyName("samplesize")]
    public int? SampleSize { get; init; }

    /// <summary>
    /// When the track was added to the library, in seconds since 1970 (tag <c>D</c>)
    /// </summary>
    [JsonPropertyName("addedTime")]
    public long? AddedTime { get; init; }
}
