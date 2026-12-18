// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// A saved playlist: an entry of <c>playlists_loop</c> of the <c>playlists</c> query
/// </summary>
public sealed record LmsSavedPlaylist
{
    /// <summary>
    /// The id of the playlist
    /// </summary>
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    /// <summary>
    /// The name of the playlist
    /// </summary>
    [JsonPropertyName("playlist")]
    public string? Name { get; init; }

    /// <summary>
    /// The address of the playlist (tag <c>u</c>)
    /// </summary>
    [JsonPropertyName("url")]
    public string? Url { get; init; }

    /// <summary>
    /// Whether the playlist belongs to an online service (tag <c>x</c>)
    /// </summary>
    [JsonPropertyName("remote")]
    public bool? Remote { get; init; }
}
