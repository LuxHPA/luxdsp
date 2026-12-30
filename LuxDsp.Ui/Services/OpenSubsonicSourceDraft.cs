// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The draft of an OpenSubsonic server, as Navidrome, with its user
/// </summary>
public sealed class OpenSubsonicSourceDraft : MusicServerDraft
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

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override Task<List<MusicLibrary>> ReadLibrariesAsync(LuxDspApi api) =>
        api.GetOpenSubsonicLibrariesAsync(this.Update());

    #endregion

    #region Private methods

    /// <summary>
    /// The save of the fields
    /// </summary>
    /// <returns>The save</returns>
    private SourceUpdate.OpenSubsonic Update() =>
        new SourceUpdate.OpenSubsonic(this.Text, this.Credentials.Update()!, this.Certificate, this.Chosen);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => "opensubsonic";

    /// <inheritdoc/>
    public override Type Fields => typeof(Components.OpenSubsonicSourceFields);

    /// <summary>
    /// The user of the server
    /// </summary>
    public CredentialsDraft Credentials { get; } = new CredentialsDraft();

    /// <summary>
    /// The server keeps the stored password: it belongs to the user and to the address written
    /// </summary>
    public bool KeepsPassword => this.Credentials.IsUser(this.StoredUsername) && this.AtSavedAddress;

    /// <inheritdoc/>
    public override bool Dirty => base.Dirty || this.Credentials.Differs(this.StoredUsername);

    /// <inheritdoc/>
    protected override MusicServerSource? Stored => this.Saved is SourceSettings.OpenSubsonic saved
        ? new MusicServerSource(saved.Address, saved.AcceptedCertificate, saved.Libraries)
        : null;

    /// <inheritdoc/>
    protected override string Username => this.Credentials.Username;

    /// <inheritdoc/>
    protected override string Password => this.Credentials.Password;

    /// <inheritdoc/>
    protected override string? AccessProblem =>
        this.Credentials.HasUsername && (this.Credentials.HasPassword || this.KeepsPassword)
            ? null
            : "source.credentialsRequired";

    /// <summary>
    /// The user whose password is stored; <see langword="null"/> without one
    /// </summary>
    private string? StoredUsername => (this.Saved as SourceSettings.OpenSubsonic)?.Username;

    #endregion
}
