// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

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
    /// When the last scan of the library ended, in seconds since 1970 as LMS writes them
    /// </summary>
    [JsonPropertyName("lastscan")]
    public string? LastScan { get; init; }

    /// <summary>
    /// Version of the server
    /// </summary>
    [JsonPropertyName("version")]
    public string? Version { get; init; }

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
    /// The players of the requested range
    /// </summary>
    [JsonPropertyName("players_loop")]
    public IReadOnlyList<LmsPlayer>? Players { get; init; }
}
