// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The saves of the source the settings pages send
/// </summary>
public static class SourceSaves
{
    #region Public methods

    /// <summary>
    /// The source as a save that keeps it as it is: the stored LMS password stays
    /// </summary>
    /// <param name="source">The source</param>
    /// <returns>The save</returns>
    public static SourceUpdate Unchanged(this SourceSettings source)
    {
        switch (source)
        {
            case SourceSettings.Lms lms:
                LmsControlUpdate? control = null;
                if (lms.Control is not null)
                {
                    CredentialsUpdate? credentials = lms.Control.Credentials is null ? null : new CredentialsUpdate(lms.Control.Credentials.Username);
                    control = new LmsControlUpdate(lms.Control.Port, credentials);
                }
                return new SourceUpdate.Lms(lms.Host, lms.Transport, control);
            case SourceSettings.Roon roon:
                return new SourceUpdate.Roon(roon.Host, roon.Transport, roon.Control);
            default:
                throw new InvalidOperationException($"no save for the source {source.GetType().Name}");
        }
    }

    #endregion
}
