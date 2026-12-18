// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources.Lms.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The values of <c>playlist shuffle</c>
/// </summary>
[JsonConverter(typeof(LmsNumberEnumConverter<LmsShuffle>))]
public enum LmsShuffle
{
    /// <summary>
    /// The queue plays in order
    /// </summary>
    Off = 0,

    /// <summary>
    /// The tracks are shuffled
    /// </summary>
    Songs = 1,

    /// <summary>
    /// The albums are shuffled, each played in order
    /// </summary>
    Albums = 2,
}
