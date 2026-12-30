// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The user of a music server in a draft, with a password that the API never shows: an empty one keeps the stored one
/// </summary>
public sealed class CredentialsDraft
{
    #region Public methods

    /// <summary>
    /// Fills the fields from the saved user
    /// </summary>
    /// <param name="saved">The name of the saved user, or <see langword="null"/> without one</param>
    public void Fill(string? saved)
    {
        this.Username = saved ?? string.Empty;
        this.Password = string.Empty;
    }

    /// <summary>
    /// Whether the fields differ from the saved user
    /// </summary>
    /// <param name="saved">The name of the saved user, or <see langword="null"/> without one</param>
    /// <returns>Whether they differ</returns>
    public bool Differs(string? saved) => this.Username != (saved ?? string.Empty) || this.HasPassword;

    /// <summary>
    /// Whether the user written is the saved one, whose password the server keeps
    /// </summary>
    /// <param name="saved">The name of the saved user, or <see langword="null"/> without one</param>
    /// <returns>Whether it is</returns>
    public bool IsUser(string? saved) => this.HasUsername && this.Username == saved;

    /// <summary>
    /// The credentials of a save
    /// </summary>
    /// <returns>The credentials, or <see langword="null"/> without a user</returns>
    public CredentialsUpdate? Update() =>
        this.HasUsername ? new CredentialsUpdate(this.Username, this.HasPassword ? this.Password : null) : null;

    #endregion

    #region Properties

    /// <summary>
    /// The name of the user
    /// </summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>
    /// The password, empty to keep the stored one
    /// </summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>
    /// A user is written
    /// </summary>
    public bool HasUsername => !string.IsNullOrEmpty(this.Username);

    /// <summary>
    /// A password is written
    /// </summary>
    public bool HasPassword => !string.IsNullOrEmpty(this.Password);

    #endregion
}
