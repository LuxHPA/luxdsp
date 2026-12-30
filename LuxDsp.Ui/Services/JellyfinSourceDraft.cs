// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The draft of Jellyfin, whose user logs in with a password or with a Quick Connect
/// </summary>
public sealed class JellyfinSourceDraft : LoginSourceDraft
{
    #region Public methods

    /// <inheritdoc/>
    public override void Fill()
    {
        base.Fill();
        this.Credentials.Fill(this.StoredUsername);
    }

    /// <inheritdoc/>
    public override SourceUpdate.Jellyfin Update(bool control) =>
        new SourceUpdate.Jellyfin(this.Text, this.Certificate, this.Chosen);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => "jellyfin";

    /// <inheritdoc/>
    public override Type Fields => typeof(Components.JellyfinSourceFields);

    /// <summary>
    /// The user logs in with a Quick Connect, rather than with the password
    /// </summary>
    public bool QuickConnect { get; set; }

    /// <summary>
    /// The user of a login with the password
    /// </summary>
    public CredentialsDraft Credentials { get; } = new CredentialsDraft();

    /// <inheritdoc/>
    public override string? LoginProblem =>
        this.Problem(this.QuickConnect || this.Credentials.HasUsername ? null : "source.credentialsRequired");

    /// <inheritdoc/>
    protected override int DefaultPort => 8096;

    /// <inheritdoc/>
    protected override SourceSettings.Jellyfin? Stored => this.Saved as SourceSettings.Jellyfin;

    /// <inheritdoc/>
    protected override string Username => this.StoredUsername ?? string.Empty;

    /// <summary>
    /// The user logged in; <see langword="null"/> without one
    /// </summary>
    private string? StoredUsername => this.Stored?.Username;

    #endregion
}
