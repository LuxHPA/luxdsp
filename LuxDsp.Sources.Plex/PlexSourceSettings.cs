// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;

namespace LuxDsp.Sources.Plex;

/// <summary>
/// The settings of a Plex music server, which <see cref="PlexAccess"/> gives
/// </summary>
/// <param name="Server">The server</param>
/// <param name="Login">The access to it</param>
/// <param name="MusicFolders">The music libraries of the server to show; none for all of them</param>
public sealed record PlexSourceSettings(PlexServer Server, PlexLogin Login, IReadOnlyList<MusicFolder> MusicFolders)
    : MusicServerSettings(MusicFolders)
{
    #region Properties

    /// <inheritdoc/>
    public override string Kind => PlexSourceProvider.SourceKind;

    /// <inheritdoc/>
    public override Uri Address => this.Server.Address;

    /// <inheritdoc/>
    public override IReadOnlyList<Uri> OtherAddresses => this.Server.OtherAddresses;

    /// <inheritdoc/>
    public override string? AcceptedCertificate => this.Server.AcceptedCertificate;

    #endregion
}

/// <summary>
/// A Plex server and how LuxDSP presents itself to it
/// </summary>
/// <param name="Address">
/// The address of the server, <c>http</c> or <c>https</c>, with its port and the path a proxy serves it under: the
/// first tried of a server of the account
/// </param>
/// <param name="AcceptedCertificate">
/// The <see cref="CertificateFingerprint"/> of the certificate to accept although this machine does not recognise it,
/// as a self-signed one; <see langword="null"/> for none
/// </param>
/// <param name="Id">The id of the server, which tells it from another one at the same address</param>
/// <param name="ClientId">The id LuxDSP has among the devices of the account</param>
public sealed record PlexServer(Uri Address, string? AcceptedCertificate, string Id, string ClientId)
{
    #region Public methods

    /// <inheritdoc/>
    public bool Equals(PlexServer? other) =>
        other is not null && this.Address == other.Address && this.AcceptedCertificate == other.AcceptedCertificate
        && this.Id == other.Id && this.ClientId == other.ClientId
        && this.OtherAddresses.SequenceEqual(other.OtherAddresses);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(this.Address, this.Id);

    #endregion

    #region Properties

    /// <summary>
    /// The other addresses the account knows the server at, tried in this order after <see cref="Address"/>; none for
    /// an address written by the user
    /// </summary>
    public IReadOnlyList<Uri> OtherAddresses { get; init; } = [];

    #endregion
}

/// <summary>
/// The access of an account to a Plex server
/// </summary>
/// <param name="AccountToken">
/// The token of the account, which <c>plex.tv</c> gives a new token of the server for once the server refuses the last
/// </param>
/// <param name="ServerToken">The token of the account for the server</param>
public sealed record PlexLogin(string AccountToken, string ServerToken)
{
    #region Public methods

    /// <inheritdoc/>
    /// <remarks>The tokens stay out of the text</remarks>
    public override string ToString() => nameof(PlexLogin);

    #endregion
}
