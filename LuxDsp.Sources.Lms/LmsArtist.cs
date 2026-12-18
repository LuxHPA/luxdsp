// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// An artist: an entry of <c>artists_loop</c> of the <c>artists</c> query
/// </summary>
public sealed record LmsArtist
{
    /// <summary>
    /// The id of the artist
    /// </summary>
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    /// <summary>
    /// The name of the artist
    /// </summary>
    [JsonPropertyName("artist")]
    public string? Name { get; init; }
}

/// <summary>
/// The result of the <c>artists</c> query
/// </summary>
public sealed record LmsArtistList
{
    /// <summary>
    /// Number of artists that match
    /// </summary>
    [JsonPropertyName("count")]
    public int? Count { get; init; }

    /// <summary>
    /// The artists of the requested range
    /// </summary>
    [JsonPropertyName("artists_loop")]
    public IReadOnlyList<LmsArtist>? Artists { get; init; }
}
