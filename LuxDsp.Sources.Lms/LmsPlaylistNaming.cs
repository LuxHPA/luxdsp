// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The result of <c>playlists new</c> and <c>playlists rename</c>
/// </summary>
public sealed record LmsPlaylistNaming
{
    /// <summary>
    /// The id of the playlist created or renamed
    /// </summary>
    [JsonPropertyName("playlist_id")]
    public string? PlaylistId { get; init; }

    /// <summary>
    /// The id of the playlist that already has the name: <c>playlists new</c> leaves it as it is in place of creating
    /// one, <c>playlists rename</c> deletes it
    /// </summary>
    [JsonPropertyName("overwritten_playlist_id")]
    public string? OverwrittenPlaylistId { get; init; }
}
