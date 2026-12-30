// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.OpenSubsonic;

/// <summary>
/// The settings of an OpenSubsonic music server
/// </summary>
/// <param name="Address">
/// The address of the server, <c>http</c> or <c>https</c>, with its port and the path a proxy serves it under
/// </param>
/// <param name="Credentials">The user of the server and its password</param>
/// <param name="AcceptsUnrecognizedCertificate">
/// Whether to accept a certificate that this machine does not recognise, as a self-signed one
/// </param>
/// <param name="MusicFolders">The ids of the music libraries of the server to show; none for all of them</param>
public sealed record OpenSubsonicSourceSettings(
    Uri Address,
    Credentials Credentials,
    bool AcceptsUnrecognizedCertificate,
    IReadOnlyList<string> MusicFolders) : SourceSettings
{
    #region Public methods

    /// <inheritdoc/>
    public bool Equals(OpenSubsonicSourceSettings? other) =>
        other is not null
        && this.Address == other.Address
        && this.Credentials == other.Credentials
        && this.AcceptsUnrecognizedCertificate == other.AcceptsUnrecognizedCertificate
        && this.MusicFolders.SequenceEqual(other.MusicFolders);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        HashCode.Combine(this.Address, this.Credentials, this.AcceptsUnrecognizedCertificate, this.MusicFolders.Count);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => OpenSubsonicSourceProvider.SourceKind;

    #endregion
}
