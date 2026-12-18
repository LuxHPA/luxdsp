// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxHPA.Common;

/// <summary>
/// The wait between two attempts: it starts at the first interval and doubles after each wait up to the maximum
/// </summary>
public sealed class ExponentialBackoff
{
    #region Fields

    /// <summary>
    /// The first interval, and the one after <see cref="Reset"/>
    /// </summary>
    private readonly TimeSpan _first;

    /// <summary>
    /// The longest interval
    /// </summary>
    private readonly TimeSpan _maximum;

    /// <summary>
    /// The interval of the next wait
    /// </summary>
    private TimeSpan _current;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the backoff at its first interval
    /// </summary>
    /// <param name="first">The first interval</param>
    /// <param name="maximum">The longest interval</param>
    public ExponentialBackoff(TimeSpan first, TimeSpan maximum)
    {
        this._first = first;
        this._maximum = maximum;
        this._current = first;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Brings the next wait back to the first interval
    /// </summary>
    public void Reset() => this._current = this._first;

    /// <summary>
    /// Waits the current interval, then doubles it up to the maximum
    /// </summary>
    /// <param name="cancellation">Stops the wait</param>
    /// <returns>A task that completes once the interval has passed</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellation"/> stopped the wait</exception>
    public async Task WaitAsync(CancellationToken cancellation)
    {
        await Task.Delay(this._current, cancellation);
        this._current = TimeSpan.FromTicks(Math.Min(this._current.Ticks * 2, this._maximum.Ticks));
    }

    #endregion
}
