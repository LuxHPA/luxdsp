// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Server.Discovery;
using LuxHPA.Protocol;
using LuxHPA.Protocol.Discovery;
using System.Net;
using System.Net.Sockets;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The answer to the players that look for LuxDSP: off on a server that listens on loopback only, and with the address
/// the server listens on when it is a specific one
/// </summary>
public sealed class DiscoveryResponderTests
{
    #region Public methods

    /// <summary>
    /// A server that listens on loopback ends the service without opening the UDP port
    /// </summary>
    [Fact]
    public async Task AServerOnLoopbackOpensNoSocket()
    {
        int port = FreeUdpPort();
        using DiscoveryResponder responder = new DiscoveryResponder(new IPEndPoint(IPAddress.Loopback, 8790), port, NullLogger.Instance);
        await responder.StartAsync(CancellationToken.None);
        await responder.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));

        using Socket taken = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        taken.Bind(new IPEndPoint(IPAddress.Any, port));
    }

    /// <summary>
    /// A request gets the name of the host, the protocol version, and the address and port the server listens on. The
    /// player sends it again until the answer comes, as the service opens its socket in the background
    /// </summary>
    [Fact]
    public async Task ARequestGetsTheAddressTheServerListensOn()
    {
        int port = FreeUdpPort();
        using DiscoveryResponder responder = new DiscoveryResponder(new IPEndPoint(IPAddress.Parse("192.0.2.10"), 8790), port, NullLogger.Instance);
        await responder.StartAsync(CancellationToken.None);
        try
        {
            using UdpClient player = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Task<UdpReceiveResult> receive = player.ReceiveAsync(timeout.Token).AsTask();
            while (!receive.IsCompleted)
            {
                await player.SendAsync(new DiscoverRequest().ToBytes(), new IPEndPoint(IPAddress.Loopback, port));
                await Task.WhenAny(receive, Task.Delay(100));
            }
            UdpReceiveResult received = await receive;

            Assert.Equal(new DiscoverAnswer(Dns.GetHostName(), ProtocolVersion.Current, "192.0.2.10", 8790), DiscoverAnswer.Read(received.Buffer));
        }
        finally
        {
            await responder.StopAsync(CancellationToken.None);
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A UDP port free on every IPv4 address at the time of the call
    /// </summary>
    /// <returns>The port</returns>
    private static int FreeUdpPort()
    {
        using Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    #endregion
}
