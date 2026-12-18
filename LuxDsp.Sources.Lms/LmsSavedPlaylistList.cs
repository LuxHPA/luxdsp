// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The result of the <c>playlists</c> query
/// </summary>
public sealed record LmsSavedPlaylistList
{
    /// <summary>
    /// Number of saved playlists
    /// </summary>
    [JsonPropertyName("count")]
    public int? Count { get; init; }

    /// <summary>
    /// The playlists of the requested range
    /// </summary>
    [JsonPropertyName("playlists_loop")]
    public IReadOnlyList<LmsSavedPlaylist>? Playlists { get; init; }
}
