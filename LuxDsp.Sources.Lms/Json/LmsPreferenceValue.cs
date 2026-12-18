// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms.Json;

/// <summary>
/// The result of the <c>pref</c> and <c>playerpref</c> queries
/// </summary>
internal sealed record LmsPreferenceValue
{
    /// <summary>
    /// The value of the preference
    /// </summary>
    [JsonPropertyName("_p2")]
    public string? Value { get; init; }
}
