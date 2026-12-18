// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The result of a query of the library with <c>tags:ZZ</c>, which answers its index alone
/// </summary>
public sealed record LmsIndexList
{
    /// <summary>
    /// The first character of the sort key of the items and the count of the items it starts, as pairs
    /// <c>[character, count]</c> in the order of the query
    /// </summary>
    [JsonPropertyName("indexList")]
    public IReadOnlyList<IReadOnlyList<JsonElement>>? Entries { get; init; }
}
