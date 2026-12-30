// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Queue;

/// <summary>
/// An entry of a queue: a track added twice has two
/// </summary>
/// <param name="id">The id of the entry in its queue</param>
/// <param name="track">The track</param>
internal sealed class QueueEntry(string id, QueueTrack track)
{
    #region Properties

    /// <summary>
    /// The id of the entry in its queue
    /// </summary>
    public string Id { get; } = id;

    /// <summary>
    /// The track
    /// </summary>
    public QueueTrack Track { get; } = track;

    /// <summary>
    /// Whether the track is among the favorites; <see langword="null"/> when it cannot be one
    /// </summary>
    public bool? Favorite { get; set; } = track.Favorite;

    #endregion
}
