// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Lms;

/// <summary>
/// What <c>playlistcontrol</c> does with the tracks it selects
/// </summary>
public enum LmsPlaylistControl
{
    /// <summary>
    /// <c>cmd:load</c>: the tracks replace the queue and play
    /// </summary>
    Load,

    /// <summary>
    /// <c>cmd:insert</c>: the tracks go after the current one
    /// </summary>
    Insert,

    /// <summary>
    /// <c>cmd:add</c>: the tracks go at the end of the queue
    /// </summary>
    Add,
}
