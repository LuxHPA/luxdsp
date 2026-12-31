// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;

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
    IReadOnlyList<MusicFolder> MusicFolders) : MusicServerSettings(MusicFolders)
{
    #region Properties

    /// <inheritdoc/>
    public override string Kind => OpenSubsonicSourceProvider.SourceKind;

    /// <inheritdoc/>
    public override Uri Address { get; } = Address;

    /// <inheritdoc/>
    public override string? AcceptedCertificate { get; } = AcceptedCertificate;

    #endregion
}
