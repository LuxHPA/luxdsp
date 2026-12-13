using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// An album: an entry of <c>albums_loop</c> of the <c>albums</c> query. The fields beyond the id come with their tags.
/// </summary>
public sealed record LmsAlbum
{
    /// <summary>
    /// The id of the album
    /// </summary>
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    /// <summary>
    /// The title of the album (tag <c>l</c>)
    /// </summary>
    [JsonPropertyName("album")]
    public string? Album { get; init; }

    /// <summary>
    /// The artist of the album (tag <c>a</c>)
    /// </summary>
    [JsonPropertyName("artist")]
    public string? Artist { get; init; }

    /// <summary>
    /// The id of the artist (tag <c>S</c>)
    /// </summary>
    [JsonPropertyName("artist_id")]
    public string? ArtistId { get; init; }

    /// <summary>
    /// The year (tag <c>y</c>)
    /// </summary>
    [JsonPropertyName("year")]
    public string? Year { get; init; }

    /// <summary>
    /// The id of the cover, for <c>/music/&lt;id&gt;/cover.jpg</c> (tag <c>j</c>)
    /// </summary>
    [JsonPropertyName("artwork_track_id")]
    public string? ArtworkTrackId { get; init; }

    /// <summary>
    /// The address of the cover of an album of an online service (tag <c>K</c>)
    /// </summary>
    [JsonPropertyName("artwork_url")]
    public string? ArtworkUrl { get; init; }

    /// <summary>
    /// Whether the album is a compilation (tag <c>w</c>)
    /// </summary>
    [JsonPropertyName("compilation")]
    public bool? Compilation { get; init; }

    /// <summary>
    /// The address that adds the album to the favorites
    /// </summary>
    [JsonPropertyName("favorites_url")]
    public string? FavoritesUrl { get; init; }

    /// <summary>
    /// The title the album takes in the favorites
    /// </summary>
    [JsonPropertyName("favorites_title")]
    public string? FavoritesTitle { get; init; }
}
