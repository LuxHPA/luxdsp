// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources.Lms.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The values of <c>playlist repeat</c>
/// </summary>
[JsonConverter(typeof(LmsNumberEnumConverter<LmsRepeat>))]
public enum LmsRepeat
{
    /// <summary>
    /// No repeat
    /// </summary>
    Off = 0,

    /// <summary>
    /// The current track repeats
    /// </summary>
    Song = 1,

    /// <summary>
    /// The whole queue repeats
    /// </summary>
    All = 2,
}
