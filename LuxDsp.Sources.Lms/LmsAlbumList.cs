// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The result of the <c>albums</c> query
/// </summary>
public sealed record LmsAlbumList
{
    /// <summary>
    /// Number of albums that match
    /// </summary>
    [JsonPropertyName("count")]
    public int? Count { get; init; }

    /// <summary>
    /// The albums of the requested range
    /// </summary>
    [JsonPropertyName("albums_loop")]
    public IReadOnlyList<LmsAlbum>? Albums { get; init; }
}
