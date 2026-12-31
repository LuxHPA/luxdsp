// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The draft of Plex
/// </summary>
public sealed class PlexSourceDraft : LoginSourceDraft
{
    #region Public methods

    /// <inheritdoc/>
    public override SourceUpdate.Plex Update(bool control) =>
        new SourceUpdate.Plex(this.Text, this.Certificate, this.Chosen);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => "plex";

    /// <inheritdoc/>
    public override Type Fields => typeof(Components.PlexSourceFields);

    /// <inheritdoc/>
    /// <remarks>Without an address the login lists the servers of the account</remarks>
    public override string? LoginProblem => this.Text.Length > 0 ? base.LoginProblem : null;

    /// <inheritdoc/>
    protected override int DefaultPort => 32400;

    /// <inheritdoc/>
    protected override SourceSettings.Plex? Stored => this.Saved as SourceSettings.Plex;

    #endregion
}
