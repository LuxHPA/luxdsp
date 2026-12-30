// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The draft of a music server the user logs in to: the login saves the fields, and a save keeps the login stored for
/// the address
/// </summary>
public abstract class LoginSourceDraft : MusicServerDraft
{
    #region Properties

    /// <inheritdoc/>
    public override string? LoginProblem => this.Problem(null);

    /// <inheritdoc/>
    protected override string? AccessProblem =>
        this.IsSaved && this.AtSavedAddress ? null : "errors.codes.login_required";

    #endregion
}
