// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Queue;

/// <summary>
/// One start of an entry in the engine: a seek or a repeat starts the same entry again
/// </summary>
/// <param name="entry">The entry</param>
/// <param name="start">The position in the track it starts from</param>
internal sealed class QueuePlayback(QueueEntry entry, TimeSpan start)
{
    #region Properties

    /// <summary>
    /// The entry
    /// </summary>
    public QueueEntry Entry { get; } = entry;

    /// <summary>
    /// The position in the track it starts from
    /// </summary>
    public TimeSpan Start { get; } = start;

    /// <summary>
    /// Whether it is heard
    /// </summary>
    public bool Heard { get; set; }

    /// <summary>
    /// Whether the engine has read the whole file, so that it takes the next one
    /// </summary>
    public bool Read { get; set; }

    #endregion
}
