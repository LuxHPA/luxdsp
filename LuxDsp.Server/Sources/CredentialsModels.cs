// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// The credentials of the music servers between the API models and the server
/// </summary>
public static class CredentialsModels
{
    #region Public methods

    /// <summary>
    /// The credentials of a save: a user without a password keeps the stored password of the same user
    /// </summary>
    /// <param name="update">The credentials of the save</param>
    /// <param name="stored">
    /// The credentials stored for the music server of the save, or <see langword="null"/> without any
    /// </param>
    /// <returns>The credentials to store</returns>
    /// <exception cref="SettingsUpdateException">A user without a password is not the stored one</exception>
    public static Credentials ToDomain(this M.CredentialsUpdate update, Credentials? stored)
    {
        if (update.Password is string password)
            return new Credentials(update.Username, password);
        if (stored is not null && stored.Username == update.Username)
            return stored;

        throw new SettingsUpdateException("the password is required for a new user", false);
    }

    #endregion
}
