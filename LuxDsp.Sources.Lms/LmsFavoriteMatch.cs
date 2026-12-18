// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The result of <c>favorites exists</c>
/// </summary>
public sealed record LmsFavoriteMatch
{
    /// <summary>
    /// Whether the track or address is among the favorites
    /// </summary>
    [JsonPropertyName("exists")]
    public bool? Exists { get; init; }

    /// <summary>
    /// The id of the favorite, such as <c>3</c> or <c>2.1</c> inside a folder, when it exists
    /// </summary>
    [JsonPropertyName("index")]
    public string? Index { get; init; }
}
