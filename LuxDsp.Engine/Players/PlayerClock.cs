// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;

namespace LuxDsp.Engine.Players;

/// <summary>
/// The player clock as seen by the server. <c>Hello</c>, <c>PlaybackStatus</c> and <c>ClockStatus</c> carry the
/// player's jiffies at sending; the offset between the two clocks is estimated from the fastest message of a recent
/// window, the one with the lowest network delay, as LMS does with its players' epoch.
/// </summary>
internal sealed class PlayerClock
{
    #region Constants

    /// <summary>
    /// Most samples kept
    /// </summary>
    private const int MaxSamples = 128;

    #endregion

    #region Static fields

    /// <summary>
    /// How long a sample counts in the estimate
    /// </summary>
    private static readonly TimeSpan s_window = TimeSpan.FromSeconds(30);

    #endregion

    #region Fields

    /// <summary>
    /// The instant the server clock starts from
    /// </summary>
    private readonly long _origin = Stopwatch.GetTimestamp();

    /// <summary>
    /// Receive instant and <c>player_ms - server_ms</c> offset of every sample, oldest first; the latest sample is
    /// always kept
    /// </summary>
    private readonly Queue<Sample> _samples = new Queue<Sample>(MaxSamples + 1);

    /// <summary>
    /// The jiffies of the latest sample, as the player sent them
    /// </summary>
    private uint _lastJiffies;

    /// <summary>
    /// The jiffies unwrapped past the 32-bit wraparound
    /// </summary>
    private ulong _playerMs;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts the estimate from the jiffies of the player's <c>Hello</c>
    /// </summary>
    /// <param name="jiffies">The jiffies of the <c>Hello</c></param>
    public PlayerClock(uint jiffies)
    {
        this._lastJiffies = jiffies;
        this._playerMs = jiffies;
        this.Record(jiffies);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Records the jiffies the player has just sent
    /// </summary>
    /// <param name="jiffies">The jiffies of the message</param>
    public void Record(uint jiffies)
    {
        long received = Stopwatch.GetTimestamp();
        this._playerMs += unchecked(jiffies - this._lastJiffies);
        this._lastJiffies = jiffies;
        long serverMs = (long)Stopwatch.GetElapsedTime(this._origin, received).TotalMilliseconds;
        this._samples.Enqueue(new Sample(received, (long)this._playerMs - serverMs));
        while (this._samples.Count > MaxSamples || Stopwatch.GetElapsedTime(this._samples.Peek().Received, received) > s_window)
            this._samples.Dequeue();
    }

    /// <summary>
    /// The player's jiffies at this instant
    /// </summary>
    /// <returns>The player's jiffies</returns>
    public uint Now()
    {
        long offset = long.MinValue;
        foreach (Sample sample in this._samples)
            offset = Math.Max(offset, sample.Offset);
        long serverMs = (long)Stopwatch.GetElapsedTime(this._origin).TotalMilliseconds;
        return unchecked((uint)(serverMs + offset));
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A reading of the player's clock
    /// </summary>
    /// <param name="Received">The server timestamp of its arrival</param>
    /// <param name="Offset">The <c>player_ms - server_ms</c> offset at its arrival</param>
    private readonly record struct Sample(long Received, long Offset);

    #endregion
}
