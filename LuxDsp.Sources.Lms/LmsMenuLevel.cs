// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// A level of a menu of LMS read without <c>menu:1</c>, such as <c>favorites items</c> or <c>globalsearch items</c>:
/// the items of a range with their full ids
/// </summary>
public sealed record LmsMenuLevel
{
    /// <summary>
    /// Number of items of the level
    /// </summary>
    [JsonPropertyName("count")]
    public int? Count { get; init; }

    /// <summary>
    /// The title of the level
    /// </summary>
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    /// <summary>
    /// The items of the requested range
    /// </summary>
    [JsonPropertyName("loop_loop")]
    public IReadOnlyList<LmsMenuItem>? Items { get; init; }
}

/// <summary>
/// An item of an <see cref="LmsMenuLevel"/>
/// </summary>
public sealed record LmsMenuItem
{
    /// <summary>
    /// The id of the item, which its <c>item_id</c> parameter takes to open or play it
    /// </summary>
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    /// <summary>
    /// The name of the item, with a second line after a line break for some services
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>
    /// The type of the item, such as <c>audio</c>, <c>playlist</c>, <c>link</c>, <c>search</c> or <c>text</c>
    /// </summary>
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    /// <summary>
    /// The address of its image, on the web server of LMS or elsewhere
    /// </summary>
    [JsonPropertyName("image")]
    public string? Image { get; init; }

    /// <summary>
    /// Whether the item plays
    /// </summary>
    [JsonPropertyName("isaudio")]
    public bool? IsAudio { get; init; }

    /// <summary>
    /// Whether the item opens a level
    /// </summary>
    [JsonPropertyName("hasitems")]
    public bool? HasItems { get; init; }

    /// <summary>
    /// The address the item plays, sent with <c>want_url:1</c>; a favorite of the library has a <c>db:</c> address, such
    /// as <c>db:album.title=…&amp;contributor.name=…</c>
    /// </summary>
    [JsonPropertyName("url")]
    public string? Url { get; init; }
}
