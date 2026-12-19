// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxHPA.SlimProto;
using LuxDsp.Sources;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LuxDsp.Transports.SlimProto;

/// <summary>
/// The SlimProto stream: one squeezelite-compatible client per player. Connects each player to the server a source
/// gives, at the address of its host, resolved at every connection.
/// </summary>
public sealed class SlimProtoTransport
{
    #region Static fields

    /// <summary>
    /// Limit for connecting to the server
    /// </summary>
    private static readonly TimeSpan s_connectTimeout = TimeSpan.FromSeconds(10);

    #endregion

    #region Fields

    /// <summary>
    /// The log of the sessions
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the transport
    /// </summary>
    /// <param name="logger">The log of the sessions</param>
    public SlimProtoTransport(ILogger logger)
    {
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Opens a session of <paramref name="player"/> with <paramref name="server"/>
    /// </summary>
    /// <param name="server">What the source tells of its server</param>
    /// <param name="player">The player</param>
    /// <param name="cancellation">Abandons the connection</param>
    /// <returns>The session</returns>
    /// <exception cref="TimeoutException">The server did not accept the connection within ten seconds</exception>
    /// <exception cref="SocketException">The host has no IPv4 address, or the connection to the server failed</exception>
    public async Task<Session> ConnectAsync(SlimProtoServer server, PlayerIdentity player, CancellationToken cancellation)
    {
        Socket socket;
        IPEndPoint peer;
        PipeReader input;
        SlimProtoWriter writer;

        socket = await OpenAsync(server, cancellation);
        try
        {
            socket.NoDelay = true;
            peer = (IPEndPoint)socket.RemoteEndPoint!;
            // Opened before the writer starts: a failed write marks the socket as no longer connected
            input = PipeReader.Create(new NetworkStream(socket, ownsSocket: false));
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        writer = new SlimProtoWriter(socket);
        try
        {
            SlimProtoSession session;

            // A writer just started has room for HELO
            writer.Send(ClientMessage.Helo(new Helo
            {
                DeviceId = 12,
                Revision = 0,
                Mac = player.Mac.ToArray(),
                Uuid = stackalloc byte[16],
                WlanChannelList = 0,
                BytesReceived = 0,
                Language = stackalloc byte[2],
                Capabilities = Capabilities,
            }));

            session = new SlimProtoSession(socket, input, peer, Encoding.UTF8.GetBytes(player.Name), writer, server.VolumeCurve, this._logger);
            return new Session(session, session);
        }
        catch
        {
            // Nothing of the session survives a failed setup
            await writer.ShutdownAsync();
            await input.CompleteAsync();
            socket.Dispose();
            throw;
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Connects a socket to <paramref name="server"/>, at the IPv4 address of its host, within ten seconds
    /// </summary>
    /// <param name="server">What the source tells of its server</param>
    /// <param name="cancellation">Abandons the connection</param>
    /// <returns>The connected socket</returns>
    /// <exception cref="TimeoutException">The server did not accept the connection within ten seconds</exception>
    /// <exception cref="SocketException">The host has no IPv4 address, or the connection to the server failed</exception>
    private static async Task<Socket> OpenAsync(SlimProtoServer server, CancellationToken cancellation)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(s_connectTimeout);
        try
        {
            IPAddress address;
            Socket socket;

            // A name takes its IPv4 address: a stream without an address of its own comes from an IPv4 peer
            address = IPAddress.TryParse(server.Host, out IPAddress? literal)
                ? literal
                : (await Dns.GetHostAddressesAsync(server.Host, AddressFamily.InterNetwork, timeout.Token)).FirstOrDefault()
                  ?? throw new SocketException((int)SocketError.HostNotFound);
            socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, server.Port), timeout.Token);
            }
            catch
            {
                socket.Dispose();
                throw;
            }

            return socket;
        }
        catch (OperationCanceledException)
        {
            if (cancellation.IsCancellationRequested)
                throw;

            throw new TimeoutException("server connect timed out");
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// HELO capabilities: the formats LMS passes untouched, then raw <c>pcm</c>. <c>alc</c> and <c>mp4</c> are ALAC
    /// and AAC in MP4 with the index before the audio; LMS types those with the index after the audio as
    /// <c>alcx</c> and <c>mp4x</c>, which a pipe cannot read, and sends them as WAV decoded by faad, so <c>wav</c>
    /// precedes <c>aac</c>, which stays for AAC ADTS. <c>ogf</c> is FLAC in Ogg. LMS normally tries the file's own
    /// format first; with that preference turned off it takes the first format in this list it has a rule for, so a
    /// format precedes every format its files can be transcoded to. <c>aif</c> follows <c>flc</c>, because LMS can
    /// convert either one into the other and FLAC files are the more common. <c>AccuratePlayPoints=1</c> tells LMS
    /// that the jiffies and elapsed of every STAT describe what the DAC presents at that instant: LMS uses every play
    /// point as is, without averaging them. <c>HasDigitalOut=1</c>, as in squeezelite-R2, makes the fixed output level
    /// available in LMS.
    /// </summary>
    private static ReadOnlySpan<byte> Capabilities => "Model=luxplayer,ModelName=LuxPlayer,Firmware=0.1.0,AccuratePlayPoints=1,HasDigitalOut=1,MaxSampleRate=768000,alc,mp4,wav,aac,ogg,ops,ogf,wvp,ape,mpc,dsf,dff,flc,aif,mp3,pcm"u8;

    /// <summary>
    /// The transport as the sources declare it
    /// </summary>
    public static TransportKind Kind { get; } = new TransportKind("slimproto");

    #endregion
}
