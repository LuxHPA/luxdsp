using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The result of the <c>serverstatus</c> query: the server, its library and its players
/// </summary>
public sealed record LmsServerStatus
{
    /// <summary>
    /// Whether a library scan is running
    /// </summary>
    [JsonPropertyName("rescan")]
    public bool? Rescan { get; init; }

    /// <summary>
    /// Name of the step of the running scan
    /// </summary>
    [JsonPropertyName("progressname")]
    public string? ProgressName { get; init; }

    /// <summary>
    /// Items done by the step of the running scan
    /// </summary>
    [JsonPropertyName("progressdone")]
    public long? ProgressDone { get; init; }

    /// <summary>
    /// Items of the step of the running scan
    /// </summary>
    [JsonPropertyName("progresstotal")]
    public long? ProgressTotal { get; init; }

    /// <summary>
    /// Time of the last scan, in seconds since the epoch
    /// </summary>
    [JsonPropertyName("lastscan")]
    public long? LastScan { get; init; }

    /// <summary>
    /// Version of the server
    /// </summary>
    [JsonPropertyName("version")]
    public string? Version { get; init; }

    /// <summary>
    /// Version available as an update, when there is one
    /// </summary>
    [JsonPropertyName("newversion")]
    public string? NewVersion { get; init; }

    /// <summary>
    /// The UUID of the server
    /// </summary>
    [JsonPropertyName("uuid")]
    public string? Uuid { get; init; }

    /// <summary>
    /// MAC address of the server
    /// </summary>
    [JsonPropertyName("mac")]
    public string? Mac { get; init; }

    /// <summary>
    /// IP address of the server
    /// </summary>
    [JsonPropertyName("ip")]
    public string? Ip { get; init; }

    /// <summary>
    /// Port of the web server
    /// </summary>
    [JsonPropertyName("httpport")]
    public int? HttpPort { get; init; }

    /// <summary>
    /// Albums in the library
    /// </summary>
    [JsonPropertyName("info total albums")]
    public long? TotalAlbums { get; init; }

    /// <summary>
    /// Artists in the library
    /// </summary>
    [JsonPropertyName("info total artists")]
    public long? TotalArtists { get; init; }

    /// <summary>
    /// Genres in the library
    /// </summary>
    [JsonPropertyName("info total genres")]
    public long? TotalGenres { get; init; }

    /// <summary>
    /// Tracks in the library
    /// </summary>
    [JsonPropertyName("info total songs")]
    public long? TotalSongs { get; init; }

    /// <summary>
    /// Playing time of the library, in seconds
    /// </summary>
    [JsonPropertyName("info total duration")]
    public double? TotalDuration { get; init; }

    /// <summary>
    /// Number of players connected to the server
    /// </summary>
    [JsonPropertyName("player count")]
    public int? PlayerCount { get; init; }

    /// <summary>
    /// The players of the requested range
    /// </summary>
    [JsonPropertyName("players_loop")]
    public IReadOnlyList<LmsPlayer>? Players { get; init; }

    /// <summary>
    /// Number of players connected to other servers of the network
    /// </summary>
    [JsonPropertyName("other player count")]
    public int? OtherPlayerCount { get; init; }

    /// <summary>
    /// The players connected to other servers of the network
    /// </summary>
    [JsonPropertyName("other_players_loop")]
    public IReadOnlyList<LmsOtherPlayer>? OtherPlayers { get; init; }
}
