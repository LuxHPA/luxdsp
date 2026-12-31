// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// What a player tells of a track while it is heard, for the music server to keep its plays
/// </summary>
/// <param name="PlayerId">The id of the player</param>
/// <param name="Track">The track</param>
/// <param name="Stage">What happens to it</param>
/// <param name="StartedAt">When the track began to be heard, the same for the whole listening</param>
/// <param name="Position">The position in the track, in seconds</param>
/// <param name="Listened">
/// The time heard since the start, in seconds: a seek leaves out what it jumps over and counts again what it repeats
/// </param>
public sealed record Listening(
    string PlayerId, Track Track, ListeningStage Stage, DateTimeOffset StartedAt, double Position, double Listened);

/// <summary>
/// A stage of a <see cref="Listening"/>
/// </summary>
public enum ListeningStage
{
    /// <summary>
    /// The track began to be heard
    /// </summary>
    Started,

    /// <summary>
    /// The track is being heard, told every 10 seconds of listening and when it goes on after a
    /// <see cref="Paused"/> or an <see cref="Ended"/>
    /// </summary>
    Progress,

    /// <summary>
    /// The track is paused
    /// </summary>
    Paused,

    /// <summary>
    /// The track ended, was stopped or left its place to another one, or its player went away: it goes on when the
    /// player comes back to it
    /// </summary>
    Ended,
}
