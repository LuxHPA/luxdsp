using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// A player connected to LMS: an entry of <c>players_loop</c> of the <c>players</c> and <c>serverstatus</c> queries
/// </summary>
public sealed record LmsPlayer
{
    /// <summary>
    /// Position of the player in the list of the server
    /// </summary>
    [JsonPropertyName("playerindex")]
    public int? PlayerIndex { get; init; }

    /// <summary>
    /// The id of the player, its MAC address for the players LMS streams to
    /// </summary>
    [JsonPropertyName("playerid")]
    public string? PlayerId { get; init; }

    /// <summary>
    /// The UUID of the player, when it has one
    /// </summary>
    [JsonPropertyName("uuid")]
    public string? Uuid { get; init; }

    /// <summary>
    /// Address and port the player connects from
    /// </summary>
    [JsonPropertyName("ip")]
    public string? Ip { get; init; }

    /// <summary>
    /// The name of the player
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>
    /// Sequence number of the player state, when the player keeps one
    /// </summary>
    [JsonPropertyName("seq_no")]
    public string? SequenceNumber { get; init; }

    /// <summary>
    /// The model id of the player, such as <c>squeezelite</c>
    /// </summary>
    [JsonPropertyName("model")]
    public string? Model { get; init; }

    /// <summary>
    /// The model name of the player
    /// </summary>
    [JsonPropertyName("modelname")]
    public string? ModelName { get; init; }

    /// <summary>
    /// Whether the player is on
    /// </summary>
    [JsonPropertyName("power")]
    public bool? Power { get; init; }

    /// <summary>
    /// Whether the player is playing
    /// </summary>
    [JsonPropertyName("isplaying")]
    public bool? IsPlaying { get; init; }

    /// <summary>
    /// The display of the player
    /// </summary>
    [JsonPropertyName("displaytype")]
    public string? DisplayType { get; init; }

    /// <summary>
    /// Whether the client is a player rather than a controller only
    /// </summary>
    [JsonPropertyName("isplayer")]
    public bool? IsPlayer { get; init; }

    /// <summary>
    /// Whether the player can be turned off
    /// </summary>
    [JsonPropertyName("canpoweroff")]
    public bool? CanPowerOff { get; init; }

    /// <summary>
    /// Whether the player is connected
    /// </summary>
    [JsonPropertyName("connected")]
    public bool? Connected { get; init; }

    /// <summary>
    /// The firmware revision of the player
    /// </summary>
    [JsonPropertyName("firmware")]
    public string? Firmware { get; init; }
}
