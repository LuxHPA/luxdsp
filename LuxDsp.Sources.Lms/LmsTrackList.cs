// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The result of the <c>tracks</c> query
/// </summary>
public sealed record LmsTrackList
{
    /// <summary>
    /// Number of tracks that match
    /// </summary>
    [JsonPropertyName("count")]
    public int? Count { get; init; }

    /// <summary>
    /// The tracks of the requested range
    /// </summary>
    [JsonPropertyName("titles_loop")]
    public IReadOnlyList<LmsTrack>? Tracks { get; init; }
}
