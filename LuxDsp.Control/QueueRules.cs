// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Control;

/// <summary>
/// What a queue that plays as the one of LMS shows of itself
/// </summary>
public static class QueueRules
{
    #region Public methods

    /// <summary>
    /// The commands a player with a current track acts on now: play out of play, pause in play, stop out of stop, seek
    /// in play or pause; next before the last track, or on it with repeat on, since on the last track with repeat off
    /// LMS goes back to the first one
    /// </summary>
    /// <param name="state">What the player does</param>
    /// <param name="hasNext">Whether a track follows the current one in the queue</param>
    /// <param name="repeat">The repeat mode</param>
    /// <param name="seekable">Whether the current track takes a seek</param>
    /// <returns>The commands</returns>
    public static PlayerCommands Commands(PlayState state, bool hasNext, RepeatMode repeat, bool seekable)
    {
        PlayerCommands commands = PlayerCommands.Previous;
        commands |= state is PlayState.Playing or PlayState.Loading ? PlayerCommands.Pause : PlayerCommands.Play;
        if (state != PlayState.Stopped)
            commands |= PlayerCommands.Stop;
        if (hasNext || repeat != RepeatMode.Off)
            commands |= PlayerCommands.Next;
        if (state != PlayState.Stopped && seekable)
            commands |= PlayerCommands.Seek;
        return commands;
    }

    /// <summary>
    /// The playing time left in a queue
    /// </summary>
    /// <param name="duration">The duration of the current track in seconds</param>
    /// <param name="position">The position in the current track in seconds</param>
    /// <param name="following">The durations in seconds of the tracks after the current one</param>
    /// <returns>The time in seconds</returns>
    public static double Remaining(double? duration, double? position, IEnumerable<double?> following) =>
        Math.Max(0, (duration ?? 0) - (position ?? 0)) + following.Sum(track => track ?? 0);

    #endregion
}
