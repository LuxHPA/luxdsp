// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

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
            lms.Control is M.LmsControlUpdate control
                ? new LmsControlSettings(
                    control.Port, control.Credentials?.ToDomain((stored as LmsSourceSettings)?.Control?.Credentials))
                : null);
    }

    /// <inheritdoc/>
    public string Address(SourceSettings settings) => ((LmsSourceSettings)settings).Host;

    /// <inheritdoc/>
    public void Map(RouteGroupBuilder session)
    {
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public string Kind => LmsSourceProvider.SourceKind;

    #endregion
}
