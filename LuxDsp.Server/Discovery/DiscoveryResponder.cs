// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol;
using LuxHPA.Protocol.Discovery;
using System.Net;
using System.Net.Sockets;

namespace LuxDsp.Server.Discovery;

/// <summary>
/// The answer to the players that look for LuxDSP on the network: a <c>discover</c> datagram on UDP, broadcast or not,
/// gets the name of the host, the protocol version and the address and port the players connect to, in unicast to its
/// sender. The socket listens on every IPv4 address whatever the server listens on, since a socket bound to one address
/// receives only the datagrams sent to that address on Linux; a server that listens on loopback only keeps the port closed
/// </summary>
public sealed partial class DiscoveryResponder : BackgroundService
{
    #region Constants

    /// <summary>
    /// The longest datagram read: a request is a few bytes, a longer one is not a request
    /// </summary>
    private const int MaxDatagram = 512;

    #endregion

    #region Fields

    /// <summary>
    /// Where the server listens for the players
    /// </summary>
    private readonly IPEndPoint _bind;

    /// <summary>
    /// The UDP port of the requests
    /// </summary>
    private readonly int _port;

    /// <summary>
    /// The log of the service
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the responder
    /// </summary>
    /// <param name="bind">Where the server listens for the players</param>
    /// <param name="port">The UDP port of the requests, <see cref="DiscoverRequest.Port"/> outside the tests</param>
    /// <param name="logger">The log of the service</param>
    public DiscoveryResponder(IPEndPoint bind, int port, ILogger logger)
    {
        this._bind = bind;
        this._port = port;
        this._logger = logger;
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// Answers the requests until the server stops; a port taken by another program leaves the players to find the
    /// server by its address
    /// </summary>
    /// <param name="stoppingToken">Fires when the server stops</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (IPAddress.IsLoopback(this._bind.Address))
        {
            LogLoopback(this._logger, this._bind);
            return;
        }
        string? address = this._bind.Address.Equals(IPAddress.Any) || this._bind.Address.Equals(IPAddress.IPv6Any)
            ? null
            : this._bind.Address.ToString();
        byte[] answer = new DiscoverAnswer(Dns.GetHostName(), ProtocolVersion.Current, address, (ushort)this._bind.Port).ToBytes();
        using Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.Bind(new IPEndPoint(IPAddress.Any, this._port));
        }
        catch (SocketException error)
        {
            LogNotListening(this._logger, this._port, error.Message);
            return;
        }
        LogListening(this._logger, this._port);
        byte[] datagram = new byte[MaxDatagram];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                SocketReceiveFromResult received = await socket.ReceiveFromAsync(datagram, SocketFlags.None, any, stoppingToken);
                if (DiscoverRequest.Read(datagram.AsSpan(0, received.ReceivedBytes)) is null)
                    continue;
                await socket.SendToAsync(answer, SocketFlags.None, received.RemoteEndPoint, stoppingToken);
            }
            catch (SocketException error)
            {
                // A sender that is gone, or a network that is down, concerns that datagram only
                LogDatagramFailed(this._logger, error.Message);
            }
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Logs that the server listens on loopback only, where no player looks for it
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="bind">Where the server listens</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "player discovery off: the server listens on loopback address={Bind}")]
    private static partial void LogLoopback(ILogger logger, IPEndPoint bind);

    /// <summary>
    /// Logs that the responder listens
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="port">The UDP port</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "player discovery listening udp_port={Port}")]
    private static partial void LogListening(ILogger logger, int port);

    /// <summary>
    /// Logs that the port of the requests could not be opened
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="port">The UDP port</param>
    /// <param name="error">The message of the failure</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "player discovery off: udp port not opened udp_port={Port} error={Error}")]
    private static partial void LogNotListening(ILogger logger, int port, string error);

    /// <summary>
    /// Logs a datagram that could not be read or answered
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="error">The message of the failure</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "player discovery datagram failed error={Error}")]
    private static partial void LogDatagramFailed(ILogger logger, string error);

    #endregion
}
