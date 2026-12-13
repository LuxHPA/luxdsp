using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms.Json;

/// <summary>
/// The <c>count</c> a command answers with, such as <c>playlistcontrol</c>
/// </summary>
internal sealed record LmsCountResult
{
    /// <summary>
    /// The count
    /// </summary>
    [JsonPropertyName("count")]
    public int? Count { get; init; }
}
