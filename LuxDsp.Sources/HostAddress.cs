// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Net.Sockets;

namespace LuxDsp.Sources;

/// <summary>
/// The address of the host of a music server
/// </summary>
public static class HostAddress
{
    #region Public methods

    /// <summary>
    /// The address <paramref name="host"/> names
    /// </summary>
    /// <param name="host">An IP address, taken as it is, or a name, which takes its first IPv4 address</param>
    /// <param name="cancellation">Abandons the resolution</param>
    /// <returns>The address</returns>
    /// <exception cref="SocketException">The name has no IPv4 address</exception>
    public static async Task<IPAddress> ResolveAsync(string host, CancellationToken cancellation) =>
        IPAddress.TryParse(host, out IPAddress? literal)
            ? literal
            : (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cancellation)).FirstOrDefault()
              ?? throw new SocketException((int)SocketError.HostNotFound);

    #endregion
}
