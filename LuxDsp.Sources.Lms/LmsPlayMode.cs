// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The <c>mode</c> of a player
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<LmsPlayMode>))]
public enum LmsPlayMode
{
    /// <summary>
    /// Stopped
    /// </summary>
    [JsonStringEnumMemberName("stop")]
    Stop,

    /// <summary>
    /// Playing
    /// </summary>
    [JsonStringEnumMemberName("play")]
    Play,

    /// <summary>
    /// Paused
    /// </summary>
    [JsonStringEnumMemberName("pause")]
    Pause,
}
