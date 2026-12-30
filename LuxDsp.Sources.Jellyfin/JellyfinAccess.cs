// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Sources.Jellyfin;

/// <summary>
/// What the settings ask a Jellyfin server before they are saved: the servers of the network, the login with a password
/// or with a Quick Connect, and the music libraries. A login takes the place of the one LuxDSP had with the same device
/// and user, whose token the server revokes at once. Unless told otherwise the failures are those of
/// <see cref="ServerCalls.AskAsync"/>, and <c>jellyfin_version_unsupported</c> for a server older than Jellyfin 12.
/// </summary>
public static class JellyfinAccess
{
    #region Constants

    /// <summary>
    /// The port the servers answer a search on
    /// </summary>
    private const int SearchPort = 7359;

    #endregion

    #region Static fields

    /// <summary>
    /// How long the answers to a search are waited for
    /// </summary>
    private static readonly TimeSpan s_searchTime = TimeSpan.FromSeconds(2);

    #endregion

    #region Public methods

    /// <summary>
    /// Searches the servers of the networks of this machine
    /// </summary>
    /// <param name="cancellationToken">Stops the search</param>
    /// <returns>The servers that answered within 2 seconds, by name</returns>
    public static Task<IReadOnlyList<FoundServer>> SearchAsync(CancellationToken cancellationToken)
    {
        IEnumerable<IPAddress> networks = NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up)
            .SelectMany(network => network.GetIPProperties().UnicastAddresses)
            .Where(address => address.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(address => new IPAddress(
                BitConverter.ToUInt32(address.Address.GetAddressBytes())
                | ~BitConverter.ToUInt32(address.IPv4Mask.GetAddressBytes())));
        return SearchAsync([.. networks.Select(network => new IPEndPoint(network, SearchPort))], cancellationToken);
    }

    /// <summary>
    /// Searches the servers that answer at some addresses
    /// </summary>
    /// <param name="targets">The addresses, of a server or the broadcast ones of a network</param>
    /// <param name="cancellationToken">Stops the search</param>
    /// <returns>The servers, by name</returns>
    internal static async Task<IReadOnlyList<FoundServer>> SearchAsync(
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
                await socket.SendToAsync("Who is JellyfinServer?"u8.ToArray(), target, cancellationToken);
            }
            catch (SocketException)
            {
                // A network that takes no broadcast has no server to find; the others are searched all the same
            }
        }

        using CancellationTokenSource time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(s_searchTime);
        byte[] answer = new byte[ushort.MaxValue];
        try
        {
            while (true)
            {
                SocketReceiveFromResult read = await socket.ReceiveFromAsync(
                    answer, new IPEndPoint(IPAddress.Any, 0), time.Token);
                if (ServerOf(answer.AsSpan(0, read.ReceivedBytes)) is FoundServer server)
                    found[server.Id] = server;
            }
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
        return [.. found.Values.OrderBy(server => server.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Logs a user in with the password, which serves only for this
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="credentials">The user and the password</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The login to save</returns>
    public static Task<JellyfinLogin> LogInAsync(
        JellyfinServer server, Credentials credentials, CancellationToken cancellationToken) =>
        AskAsync(server, null, async (client, token) => LoginOf(await client.PostAsync(
            "Users/AuthenticateByName",
            new JellyfinPassword(credentials.Username, credentials.Password),
            JellyfinJsonContext.Default.JellyfinPassword,
            JellyfinJsonContext.Default.JellyfinAuthentication,
            token)), cancellationToken);

    /// <summary>
    /// Starts a login the user approves on another device, where they are logged in: they type the code there
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The Quick Connect, which the server keeps for some minutes</returns>
    /// <exception cref="ControlException">
    /// The administrator turned it off: <c>jellyfin_quick_connect_off</c>
    /// </exception>
    public static Task<QuickConnect> StartQuickConnectAsync(
        JellyfinServer server, CancellationToken cancellationToken) =>
        AskAsync(server, null, async (client, token) =>
        {
            try
            {
                JellyfinQuickConnect started = await client.PostAsync(
                    "QuickConnect/Initiate",
                    new JellyfinSecret(""),
                    JellyfinJsonContext.Default.JellyfinSecret,
                    JellyfinJsonContext.Default.JellyfinQuickConnect,
                    token);
                return new QuickConnect(started.Secret, started.Code);
            }
            catch (HttpRequestException error)
            {
                if (error.StatusCode != HttpStatusCode.Unauthorized)
                    throw;

                throw new ControlException(ControlErrorKind.Unavailable, "jellyfin_quick_connect_off", error);
            }
        }, cancellationToken);

    /// <summary>
    /// Whether the user approved a Quick Connect, to ask every few seconds
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="secret">The <see cref="QuickConnect.Secret"/></param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>Whether <see cref="FinishQuickConnectAsync"/> can follow</returns>
    /// <exception cref="ControlException">
    /// The server no longer has it: <c>jellyfin_quick_connect_expired</c>
    /// </exception>
    public static Task<bool> IsQuickConnectApprovedAsync(
        JellyfinServer server, string secret, CancellationToken cancellationToken) =>
        AskQuickConnectAsync(server, async (client, token) => (await client.GetAsync(
            "QuickConnect/Connect",
            JellyfinJsonContext.Default.JellyfinQuickConnect,
            token,
            new Parameter("secret", secret))).Authenticated, cancellationToken);

    /// <summary>
    /// Logs in the user who approved a Quick Connect
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="secret">The <see cref="QuickConnect.Secret"/></param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The login to save</returns>
    /// <exception cref="ControlException">
    /// The server no longer has it: <c>jellyfin_quick_connect_expired</c>
    /// </exception>
    public static Task<JellyfinLogin> FinishQuickConnectAsync(
        JellyfinServer server, string secret, CancellationToken cancellationToken) =>
        AskQuickConnectAsync(server, async (client, token) => LoginOf(await client.PostAsync(
            "Users/AuthenticateWithQuickConnect",
            new JellyfinSecret(secret),
            JellyfinJsonContext.Default.JellyfinSecret,
            JellyfinJsonContext.Default.JellyfinAuthentication,
            token)), cancellationToken);

    /// <summary>
    /// Reads the music libraries of a server
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="login">The access to it</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The libraries the user has access to</returns>
    public static Task<IReadOnlyList<MusicFolder>> ReadMusicFoldersAsync(
        JellyfinServer server, JellyfinLogin login, CancellationToken cancellationToken) =>
        AskAsync(server, login.Token, (client, token) => client.GetMusicFoldersAsync(token), cancellationToken);

    #endregion

    #region Private methods

    /// <summary>
    /// Asks a server something, once its version is one LuxDSP works with
    /// </summary>
    /// <typeparam name="T">The answer</typeparam>
    /// <param name="server">The server</param>
    /// <param name="accessToken">The token of the user; <see langword="null"/> before the login</param>
    /// <param name="ask">The requests</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The answer</returns>
    private static async Task<T> AskAsync<T>(
        JellyfinServer server,
        string? accessToken,
        Func<JellyfinClient, CancellationToken, Task<T>> ask,
        CancellationToken cancellationToken)
    {
        using JellyfinClient client = new JellyfinClient(server, accessToken);
        return await ServerCalls.AskAsync(
            JellyfinSourceProvider.SourceKind,
            async token =>
            {
                if (await client.ProblemAsync(token) is string problem)
                    throw new ControlException(
                        ControlErrorKind.Unavailable,
                        "jellyfin_version_unsupported",
                        new NotSupportedException(problem));

                return await ask(client, token);
            },
            cancellationToken);
    }

    /// <summary>
    /// Asks a server something of a Quick Connect, which it forgets after some minutes
    /// </summary>
    /// <typeparam name="T">The answer</typeparam>
    /// <param name="server">The server</param>
    /// <param name="ask">The requests</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The answer</returns>
    private static async Task<T> AskQuickConnectAsync<T>(
        JellyfinServer server,
        Func<JellyfinClient, CancellationToken, Task<T>> ask,
        CancellationToken cancellationToken)
    {
        try
        {
            return await AskAsync(server, null, ask, cancellationToken);
        }
        catch (ControlException error)
        {
            if (error.Kind != ControlErrorKind.NotFound)
                throw;

            throw new ControlException(ControlErrorKind.Unavailable, "jellyfin_quick_connect_expired", error);
        }
    }

    /// <summary>
    /// The login of an answer
    /// </summary>
    /// <param name="answer">The answer</param>
    /// <returns>The login</returns>
    private static JellyfinLogin LoginOf(JellyfinAuthentication answer) =>
        new JellyfinLogin(answer.User.Id, answer.User.Name ?? "", answer.AccessToken);

    /// <summary>
    /// The server of an answer to a search
    /// </summary>
    /// <param name="answer">The answer</param>
    /// <returns>The server; <see langword="null"/> when the answer is of something else</returns>
    private static FoundServer? ServerOf(ReadOnlySpan<byte> answer)
    {
        try
        {
            JellyfinAnnouncement? told = JsonSerializer.Deserialize(
                answer, JellyfinJsonContext.Default.JellyfinAnnouncement);
            return told?.Id is string id && Uri.TryCreate(told.Address, UriKind.Absolute, out Uri? address)
                && ServerAddress.Problem(address) is null
                ? new FoundServer(id, told.Name ?? address.Host, address)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    #endregion
}

/// <summary>
/// A server found on the network
/// </summary>
/// <param name="Id">The id of the server</param>
/// <param name="Name">Its name</param>
/// <param name="Address">
/// The address it gives itself: in a container without a published address, one only the container knows
/// </param>
public sealed record FoundServer(string Id, string Name, Uri Address);

/// <summary>
/// A login the user approves on another device
/// </summary>
/// <param name="Secret">What the login goes on with, which is not shown</param>
/// <param name="Code">The code the user types on the other device</param>
public sealed record QuickConnect(string Secret, string Code);
