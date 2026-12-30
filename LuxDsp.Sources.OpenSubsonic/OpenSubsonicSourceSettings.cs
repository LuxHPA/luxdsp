// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.OpenSubsonic;

/// <summary>
/// The settings of an OpenSubsonic music server
/// </summary>
/// <param name="Address">
/// The address of the server, <c>http</c> or <c>https</c>, with its port and the path a proxy serves it under
/// </param>
/// <param name="Credentials">The user of the server and its password</param>
/// <param name="AcceptedCertificate">
/// The <see cref="CertificateFingerprint"/> of the certificate to accept although this machine does not recognise it,
/// as a self-signed one; <see langword="null"/> for none
/// </param>
/// <param name="MusicFolders">The music libraries of the server to show; none for all of them</param>
public sealed record OpenSubsonicSourceSettings(
    Uri Address,
    Credentials Credentials,
    string? AcceptedCertificate,
    IReadOnlyList<MusicFolder> MusicFolders) : SourceSettings
{
    #region Public methods

    /// <inheritdoc/>
    public bool Equals(OpenSubsonicSourceSettings? other) =>
        other is not null
        && this.Address == other.Address
        && this.Credentials == other.Credentials
        && this.AcceptedCertificate == other.AcceptedCertificate
        && this.MusicFolders.SequenceEqual(other.MusicFolders);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        HashCode.Combine(this.Address, this.Credentials, this.AcceptedCertificate, this.MusicFolders.Count);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => OpenSubsonicSourceProvider.SourceKind;

    #endregion
}

/// <summary>
/// A music library of the server
/// </summary>
/// <param name="Id">The id</param>
/// <param name="Name">The name</param>
public sealed record MusicFolder(string Id, string Name);
