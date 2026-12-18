// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms.Json;

/// <summary>
/// The <c>count</c> a command answers with, such as <c>playlistcontrol</c>
/// </summary>
internal sealed record LmsCountResult
{
    /// <summary>
    /// The count
    /// </summary>
    [JsonPropertyName("count")]
    public int? Count { get; init; }
}
