// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Queue;

namespace LuxDsp.Sources.Plex;

/// <summary>
/// The settings of a Plex music server, which <see cref="PlexAccess"/> gives
/// </summary>
/// <param name="Server">The server</param>
/// <param name="Login">The access to it; <see langword="null"/> for a server without an account</param>
/// <param name="MusicFolders">The music libraries of the server to show; none for all of them</param>
public sealed record PlexSourceSettings(PlexServer Server, PlexLogin? Login, IReadOnlyList<MusicFolder> MusicFolders)
    : MusicServerSettings(MusicFolders)
{
    #region Properties

    /// <inheritdoc/>
    public override string Kind => PlexSourceProvider.SourceKind;

    #endregion
}

/// <summary>
/// A Plex server and how LuxDSP presents itself to it
/// </summary>
/// <param name="Address">
/// The address of the server, <c>http</c> or <c>https</c>, with its port and the path a proxy serves it under
/// </param>
/// <param name="AcceptedCertificate">
/// The <see cref="CertificateFingerprint"/> of the certificate to accept although this machine does not recognise it,
/// as a self-signed one; <see langword="null"/> for none
/// </param>
/// <param name="Id">The id of the server, the same at each of its addresses</param>
/// <param name="Name">Its name in the account; empty for a server without one</param>
/// <param name="ClientId">The id LuxDSP has among the devices of the account</param>
public sealed record PlexServer(Uri Address, string? AcceptedCertificate, string Id, string Name, string ClientId);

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
