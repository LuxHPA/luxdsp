// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The draft of Jellyfin, whose user changes only with a login: the login saves the fields, and a save keeps the login
/// stored for the address
/// </summary>
public sealed class JellyfinSourceDraft : MusicServerDraft
{
    #region Public methods

    /// <inheritdoc/>
    public override void Fill()
    {
        base.Fill();
        this.Credentials.Fill(this.StoredUsername);
    }

    /// <inheritdoc/>
    public override SourceUpdate? Update(bool control) => this.Update();

    /// <summary>
    /// The save of the fields
    /// </summary>
    /// <returns>The save</returns>
    public SourceUpdate.Jellyfin Update() =>
        new SourceUpdate.Jellyfin(this.Text, this.Certificate, this.Chosen);

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override Task<List<MusicLibrary>> ReadLibrariesAsync(LuxDspApi api) =>
        api.GetJellyfinLibrariesAsync(this.Update());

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
    protected override MusicServerSource? Stored => this.Saved is SourceSettings.Jellyfin saved
        ? new MusicServerSource(saved.Address, saved.AcceptedCertificate, saved.Libraries)
        : null;

    /// <inheritdoc/>
    protected override string Username => this.StoredUsername ?? string.Empty;

    /// <inheritdoc/>
    protected override string? AccessProblem =>
        this.IsSaved && this.AtSavedAddress ? null : "errors.codes.jellyfin_login_required";

    /// <summary>
    /// The user logged in; <see langword="null"/> without one
    /// </summary>
    private string? StoredUsername => (this.Saved as SourceSettings.Jellyfin)?.Username;

    #endregion
}
