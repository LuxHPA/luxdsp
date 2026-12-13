using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// A player connected to another server of the network: an entry of <c>other_players_loop</c> of <c>serverstatus</c>
/// </summary>
public sealed record LmsOtherPlayer
{
    /// <summary>
    /// The id of the player
    /// </summary>
    [JsonPropertyName("playerid")]
    public string? PlayerId { get; init; }

    /// <summary>
    /// The name of the player
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>
    /// The model id of the player
    /// </summary>
    [JsonPropertyName("model")]
    public string? Model { get; init; }

    /// <summary>
    /// The name of the server the player is connected to
    /// </summary>
    [JsonPropertyName("server")]
    public string? Server { get; init; }

    /// <summary>
    /// The web address of that server
    /// </summary>
    [JsonPropertyName("serverurl")]
    public string? ServerUrl { get; init; }
}
