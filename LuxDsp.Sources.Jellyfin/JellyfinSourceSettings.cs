// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Text;

namespace LuxDsp.Sources.Jellyfin;

/// <summary>
/// The settings of a Jellyfin music server. The password of the user is not among them: <see cref="JellyfinAccess"/>
/// gives the token that stands for it.
/// </summary>
/// <param name="Server">The server</param>
/// <param name="Login">The access to it</param>
/// <param name="MusicFolders">The music libraries of the server to show; none for all of them</param>
public sealed record JellyfinSourceSettings(
    JellyfinServer Server, JellyfinLogin Login, IReadOnlyList<MusicFolder> MusicFolders) : SourceSettings
{
    #region Public methods

    /// <inheritdoc/>
    public bool Equals(JellyfinSourceSettings? other) =>
        other is not null
        && this.Server == other.Server
        && this.Login == other.Login
        && this.MusicFolders.SequenceEqual(other.MusicFolders);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(this.Server, this.Login, this.MusicFolders.Count);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => JellyfinSourceProvider.SourceKind;

    #endregion
}

/// <summary>
/// A Jellyfin server and how LuxDSP presents itself to it
/// </summary>
/// <param name="Address">
/// The address of the server, <c>http</c> or <c>https</c>, with its port and the path a proxy serves it under
/// </param>
/// <param name="AcceptedCertificate">
/// The <see cref="CertificateFingerprint"/> of the certificate to accept although this machine does not recognise it,
/// as a self-signed one; <see langword="null"/> for none
/// </param>
/// <param name="DeviceId">
/// The id LuxDSP has among the devices of the server. The server keeps one token for each device and user: with the
/// same id a new login takes the place of the last one, and with another id it adds a device.
/// </param>
public sealed record JellyfinServer(Uri Address, string? AcceptedCertificate, string DeviceId);

/// <summary>
/// The access of a user to a Jellyfin server
/// </summary>
/// <param name="UserId">The id of the user</param>
/// <param name="Username">The name of the user</param>
/// <param name="Token">The token, which the server takes in place of the password until it is revoked</param>
public sealed record JellyfinLogin(string UserId, string Username, string Token)
{
    #region Private methods

    /// <summary>
    /// Prints the login without its token
    /// </summary>
    /// <param name="builder">Takes the text</param>
    /// <returns>Whether there is a text</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("UserId = ").Append(this.UserId).Append(", Username = ").Append(this.Username);
        return true;
    }

    #endregion
}
