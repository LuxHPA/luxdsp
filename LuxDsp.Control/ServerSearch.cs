// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol.Discovery;
using System.Net;
using System.Net.Sockets;

namespace LuxDsp.Control;

/// <summary>
/// The search of the music servers of a kind on the networks of this machine: a question goes to their broadcast
/// addresses, and the servers answer the sender
/// </summary>
public sealed class ServerSearch
{
    #region Static fields

    /// <summary>
    /// How long the answers are waited for
    /// </summary>
    private static readonly TimeSpan s_time = TimeSpan.FromSeconds(2);

    #endregion

    #region Fields

    /// <summary>
    /// The port the servers answer on
    /// </summary>
    private readonly int _port;

    /// <summary>
    /// The question
    /// </summary>
    private readonly byte[] _question;

    /// <summary>
    /// The server of an answer and of its sender; <see langword="null"/> when the answer is of something else
    /// </summary>
    private readonly Func<ReadOnlySpan<byte>, IPAddress, FoundServer?> _read;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the search of a kind of server
    /// </summary>
    /// <param name="port">The port the servers answer on</param>
    /// <param name="question">The question</param>
    /// <param name="read">
    /// The server of an answer and of its sender; <see langword="null"/> when the answer is of something else
    /// </param>
    public ServerSearch(int port, byte[] question, Func<ReadOnlySpan<byte>, IPAddress, FoundServer?> read)
    {
        this._port = port;
        this._question = question;
        this._read = read;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Searches the servers of the networks of this machine
    /// </summary>
    /// <param name="cancellationToken">Stops the search</param>
    /// <returns>The servers that answered within 2 seconds, by name</returns>
    public Task<IReadOnlyList<FoundServer>> RunAsync(CancellationToken cancellationToken) =>
        this.RunAsync(
            [.. LocalNetwork.Broadcasts().Select(network => new IPEndPoint(network, this._port))], cancellationToken);

    /// <summary>
    /// Searches the servers that answer at some addresses
    /// </summary>
    /// <param name="targets">The addresses, of a server or the broadcast ones of a network</param>
    /// <param name="cancellationToken">Stops the search</param>
    /// <returns>
    /// The servers, by name, each as it answered first: one on more networks answers from its address on each
    /// </returns>
    public async Task<IReadOnlyList<FoundServer>> RunAsync(
        IReadOnlyList<IPEndPoint> targets, CancellationToken cancellationToken)
    {
        Dictionary<string, FoundServer> found = new Dictionary<string, FoundServer>(StringComparer.Ordinal);
        using Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.EnableBroadcast = true;
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        foreach (IPEndPoint target in targets)
        {
            try
            {
                await socket.SendToAsync(this._question, target, cancellationToken);
            }
            catch (SocketException)
            {
                // A network that takes no broadcast has no server to find; the others are searched all the same
            }
        }

        using CancellationTokenSource time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(s_time);
        byte[] answer = new byte[ushort.MaxValue];
        try
        {
            while (true)
            {
                SocketReceiveFromResult read = await socket.ReceiveFromAsync(
                    answer, new IPEndPoint(IPAddress.Any, 0), time.Token);
                IPAddress sender = ((IPEndPoint)read.RemoteEndPoint).Address;
                if (this._read(answer.AsSpan(0, read.ReceivedBytes), sender) is FoundServer server)
                    found.TryAdd(server.Id, server);
            }
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
        return [.. found.Values.OrderBy(server => server.Name, StringComparer.OrdinalIgnoreCase)];
    }

    #endregion
}

/// <summary>
/// A music server found on the network
/// </summary>
/// <param name="Id">The id of the server</param>
/// <param name="Name">Its name</param>
/// <param name="Address">Its address</param>
public sealed record FoundServer(string Id, string Name, Uri Address);
