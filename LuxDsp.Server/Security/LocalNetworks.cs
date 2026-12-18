// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LuxDsp.Server.Security;

/// <summary>
/// The addresses that are not public: the private networks of RFC 1918, loopback, link-local, the unique local IPv6
/// addresses, and the /64 prefixes of the global IPv6 addresses of this server, read again every
/// <see cref="s_refresh"/>
/// </summary>
public sealed class LocalNetworks
{
    #region Constants

    /// <summary>
    /// The length of the prefix of an IPv6 network of the home
    /// </summary>
    private const int Ipv6NetworkPrefix = 64;

    #endregion

    #region Static fields

    /// <summary>
    /// The networks that are never public
    /// </summary>
    private static readonly IPNetwork[] s_private =
    [
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"),
        IPNetwork.Parse("::1/128"),
        IPNetwork.Parse("fe80::/10"),
        IPNetwork.Parse("fc00::/7"),
    ];

    /// <summary>
    /// How long the prefixes of the server are kept before they are read again
    /// </summary>
    private static readonly TimeSpan s_refresh = TimeSpan.FromSeconds(60);

    #endregion

    #region Fields

    /// <summary>
    /// The prefixes of the global IPv6 addresses of the server as last read, replaced whole; <see langword="null"/>
    /// before the first read
    /// </summary>
    private ServerPrefixes? _serverPrefixes;

    #endregion

    #region Public methods

    /// <summary>
    /// The form in which addresses are compared and shown: an IPv4-mapped address as IPv4, an IPv6 address without
    /// its scope
    /// </summary>
    /// <param name="address">The address</param>
    /// <returns>The address in its canonical form</returns>
    public static IPAddress Canonical(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : new IPAddress(address.GetAddressBytes());

    /// <summary>
    /// The network of an IPv6 address: its prefix of <see cref="Ipv6NetworkPrefix"/> bits, from which a host takes its
    /// addresses
    /// </summary>
    /// <param name="address">The IPv6 address</param>
    /// <returns>The first address of the network, without a scope</returns>
    public static IPAddress Ipv6Network(IPAddress address)
    {
        byte[] bytes = address.GetAddressBytes();
        Array.Clear(bytes, Ipv6NetworkPrefix / 8, bytes.Length - Ipv6NetworkPrefix / 8);
        return new IPAddress(bytes);
    }

    /// <summary>
    /// Whether <paramref name="address"/> is not public
    /// </summary>
    /// <param name="address">The address, in the form of <see cref="Canonical"/></param>
    /// <returns>Whether the address is in a network of the home</returns>
    public bool Contains(IPAddress address)
    {
        foreach (IPNetwork network in s_private)
        {
            if (network.Contains(address))
                return true;
        }
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return false;

        long now = Environment.TickCount64;
        ServerPrefixes? read = this._serverPrefixes;
        if (read is null || now - read.ReadAt > s_refresh.TotalMilliseconds)
        {
            List<IPNetwork> prefixes = new List<IPNetwork>();
            foreach (NetworkInterface card in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (card.OperationalStatus != OperationalStatus.Up)
                    continue;
                foreach (UnicastIPAddressInformation unicast in card.GetIPProperties().UnicastAddresses)
                {
                    IPAddress own = unicast.Address;
                    if (own.AddressFamily != AddressFamily.InterNetworkV6 || own.IsIPv6LinkLocal || IPAddress.IsLoopback(own))
                        continue;
                    prefixes.Add(new IPNetwork(Ipv6Network(own), Ipv6NetworkPrefix));
                }
            }
            read = new ServerPrefixes(prefixes, now);
            this._serverPrefixes = read;
        }
        foreach (IPNetwork prefix in read.Prefixes)
        {
            if (prefix.Contains(address))
                return true;
        }
        return false;
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// The prefixes of the server and when they were read
    /// </summary>
    /// <param name="Prefixes">The /64 prefixes of the global IPv6 addresses of the server</param>
    /// <param name="ReadAt">When they were read, in milliseconds of the tick counter</param>
    private sealed record ServerPrefixes(List<IPNetwork> Prefixes, long ReadAt);

    #endregion
}
