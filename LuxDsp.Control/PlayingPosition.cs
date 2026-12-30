// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;

namespace LuxDsp.Control;

/// <summary>
/// The position of the current track as last told, which moves on by itself while the player plays
/// </summary>
/// <param name="seconds">The position told, in seconds</param>
/// <param name="moving">Whether the player plays</param>
public sealed class PlayingPosition(double seconds, bool moving)
{
    #region Fields

    /// <summary>
    /// The <see cref="Stopwatch"/> timestamp the position was told at
    /// </summary>
    private readonly long _toldAt = Stopwatch.GetTimestamp();

    #endregion

    #region Public methods

    /// <summary>
    /// The position now, within the track
    /// </summary>
    /// <param name="duration">The duration of the track in seconds, when it has one</param>
    /// <returns>The position in seconds</returns>
    public double Now(double? duration)
    {
        double position = Math.Max(0, this.Told + (moving ? Stopwatch.GetElapsedTime(this._toldAt).TotalSeconds : 0));
        return duration.HasValue ? Math.Min(position, duration.Value) : position;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The position told, in seconds
    /// </summary>
    public double Told { get; } = seconds;

    #endregion
}
