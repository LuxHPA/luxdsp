// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// The settings of a music server whose players LuxDSP keeps the queues of
/// </summary>
/// <param name="MusicFolders">The music libraries of the server to show; none for all of them</param>
public abstract record MusicServerSettings(IReadOnlyList<MusicFolder> MusicFolders) : SourceSettings
{
    #region Public methods

    /// <inheritdoc/>
    public virtual bool Equals(MusicServerSettings? other) =>
        base.Equals(other) && this.MusicFolders.SequenceEqual(other!.MusicFolders);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), this.MusicFolders.Count);

    #endregion

    #region Properties

    /// <summary>
    /// The address of the server, <c>http</c> or <c>https</c>, with its port and the path a proxy serves it under
    /// </summary>
    public abstract Uri Address { get; }

    /// <summary>
    /// The other addresses the server is reached at, tried in this order after <see cref="Address"/>
    /// </summary>
    public virtual IReadOnlyList<Uri> OtherAddresses => [];

    /// <summary>
    /// The <see cref="CertificateFingerprint"/> of the certificate to accept although this machine does not recognise
    /// it, as a self-signed one; <see langword="null"/> for none
    /// </summary>
    public abstract string? AcceptedCertificate { get; }

    #endregion
}
