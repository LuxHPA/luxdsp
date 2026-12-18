// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Server.Settings;

/// <summary>
/// Why a settings update was refused
/// </summary>
public sealed class SettingsUpdateException : Exception
{
    #region Constructor

    /// <summary>
    /// Creates the refusal of an update
    /// </summary>
    /// <param name="message">Why the update was refused</param>
    /// <param name="conflict">Whether the update carried a stale revision</param>
    public SettingsUpdateException(string message, bool conflict) : base(message)
    {
        this.Conflict = conflict;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The update carried a revision that is no longer the current one
    /// </summary>
    public bool Conflict { get; }

    #endregion
}
