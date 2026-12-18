// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// A genre: an entry of <c>genres_loop</c> of the <c>genres</c> query
/// </summary>
public sealed record LmsGenre
{
    /// <summary>
    /// The id of the genre
    /// </summary>
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    /// <summary>
    /// The name of the genre
    /// </summary>
    [JsonPropertyName("genre")]
    public string? Name { get; init; }
}

/// <summary>
/// The result of the <c>genres</c> query
/// </summary>
public sealed record LmsGenreList
{
    /// <summary>
    /// Number of genres that match
    /// </summary>
    [JsonPropertyName("count")]
    public int? Count { get; init; }

    /// <summary>
    /// The genres of the requested range
    /// </summary>
    [JsonPropertyName("genres_loop")]
    public IReadOnlyList<LmsGenre>? Genres { get; init; }
}
