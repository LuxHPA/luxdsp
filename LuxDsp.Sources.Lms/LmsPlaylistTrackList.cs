// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The result of the <c>playlists tracks</c> query
/// </summary>
public sealed record LmsPlaylistTrackList
{
    /// <summary>
    /// Number of tracks of the playlist
    /// </summary>
    [JsonPropertyName("count")]
    public int? Count { get; init; }

    /// <summary>
    /// The name of the playlist
    /// </summary>
    [JsonPropertyName("__playlistTitle")]
    public string? PlaylistTitle { get; init; }

    /// <summary>
    /// The tracks of the requested range
    /// </summary>
    [JsonPropertyName("playlisttracks_loop")]
    public IReadOnlyList<LmsTrack>? Tracks { get; init; }
}
