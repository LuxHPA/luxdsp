// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Control;

/// <summary>
/// A handle of <see cref="IPlayerControl.Follow"/>, which lets go of the player once however often it is disposed
/// </summary>
/// <param name="release">Lets go of the player</param>
public sealed class FollowHandle(Action release) : IDisposable
{
    #region Fields

    /// <summary>
    /// Whether the handle was disposed, 1 once it was
    /// </summary>
    private int _disposed;

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref this._disposed, 1) == 0)
            release();
    }

    #endregion
}
