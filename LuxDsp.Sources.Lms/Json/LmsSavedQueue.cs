using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms.Json;

/// <summary>
/// The result of <c>playlist save</c>
/// </summary>
internal sealed record LmsSavedQueue
{
    /// <summary>
    /// The id of the saved playlist
    /// </summary>
    [JsonPropertyName("__playlist_id")]
    public string? PlaylistId { get; init; }
}
