// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The answer of <c>apps</c>, the online services and apps of the server, or of <c>radios</c>, its catalogs of internet
/// radio: each entry is a menu of its own
/// </summary>
public sealed record LmsCatalogList
{
    /// <summary>
    /// Number of entries
    /// </summary>
    [JsonPropertyName("count")]
    public int? Count { get; init; }

    /// <summary>
    /// The entries of <c>apps</c>
    /// </summary>
    [JsonPropertyName("appss_loop")]
    public IReadOnlyList<LmsCatalogEntry>? Apps { get; init; }

    /// <summary>
    /// The entries of <c>radios</c>
    /// </summary>
    [JsonPropertyName("radioss_loop")]
    public IReadOnlyList<LmsCatalogEntry>? Radios { get; init; }

    /// <summary>
    /// The entries of the answer
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<LmsCatalogEntry> Entries => this.Apps ?? this.Radios ?? Array.Empty<LmsCatalogEntry>();
}

/// <summary>
/// An entry of an <see cref="LmsCatalogList"/>
/// </summary>
public sealed record LmsCatalogEntry
{
    /// <summary>
    /// The command of its menu, such as <c>qobuz</c> or <c>local</c>, read with <c>&lt;cmd&gt; items</c>
    /// </summary>
    [JsonPropertyName("cmd")]
    public string? Command { get; init; }

    /// <summary>
    /// The name
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>
    /// The kind of the menu: <c>xmlbrowser</c> for a menu of levels, <c>xmlbrowser_search</c> for a search, which reads
    /// its matches with <c>&lt;cmd&gt; items &lt;start&gt; &lt;count&gt; search:&lt;text&gt;</c>
    /// </summary>
    [JsonPropertyName("type")]
    public string? Type { get; init; }
}
