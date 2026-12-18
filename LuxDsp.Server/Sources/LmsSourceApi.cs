// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxDsp.Sources.Lms;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// LMS between the server and the API: the password of its control stays in the server
/// </summary>
public sealed class LmsSourceApi : ISourceApi
{
    #region Public methods

    /// <inheritdoc/>
    public M.SourceSettings ToModel(SourceSettings settings)
    {
        LmsSourceSettings lms = (LmsSourceSettings)settings;
        M.LmsControl? control = null;
        if (lms.Control is not null)
        {
            M.LmsUser? user = null;
            if (lms.Control.Credentials is not null)
                user = new M.LmsUser(lms.Control.Credentials.Username);
            control = new M.LmsControl(lms.Control.Port, user);
        }

        return new M.SourceSettings.Lms(lms.Host, lms.Transport.ToModel(), control);
    }

    /// <inheritdoc/>
    public SourceSettings ToDomain(M.SourceUpdate update, SourceSettings? stored)
    {
        M.SourceUpdate.Lms lms = (M.SourceUpdate.Lms)update;

        return new LmsSourceSettings(
            lms.Host,
            lms.Transport.ToDomain(),
            lms.Control is M.LmsControlUpdate control ? new LmsControlSettings(control.Port, Credentials(control.Credentials, stored)) : null);
    }

    /// <inheritdoc/>
    public string Host(SourceSettings settings) => ((LmsSourceSettings)settings).Host;

    /// <inheritdoc/>
    public void Map(RouteGroupBuilder session)
    {
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The credentials of a save: a user without a password keeps the stored password of the same user
    /// </summary>
    /// <param name="update">The credentials of the save</param>
    /// <param name="stored">The settings of the source in force, or <see langword="null"/> without one</param>
    /// <returns>The credentials to store, or <see langword="null"/> without a user</returns>
    /// <exception cref="SettingsUpdateException">A user without a password is not the stored one</exception>
    private static Credentials? Credentials(M.CredentialsUpdate? update, SourceSettings? stored)
    {
        if (update is null)
            return null;
        if (update.Password is string password)
            return new Credentials(update.Username, password);
        Credentials? kept = (stored as LmsSourceSettings)?.Control?.Credentials;
        if (kept is not null && kept.Username == update.Username)
            return kept;

        throw new SettingsUpdateException("source.control.credentials.password is required for a new user", false);
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public string Kind => LmsSourceProvider.SourceKind;

    #endregion
}
