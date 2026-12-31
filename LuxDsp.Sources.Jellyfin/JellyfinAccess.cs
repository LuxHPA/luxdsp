// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Net;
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
    #region Public methods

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
            JellyfinQuickConnect started = await WhileOnAsync(client.PostAsync(
                "QuickConnect/Initiate",
                new JellyfinSecret(""),
                JellyfinJsonContext.Default.JellyfinSecret,
                JellyfinJsonContext.Default.JellyfinQuickConnect,
                token));
            return new QuickConnect(started.Secret, started.Code);
        }, cancellationToken);

    /// <summary>
    /// Whether the user approved a Quick Connect, to ask every few seconds
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="secret">The <see cref="QuickConnect.Secret"/></param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>Whether <see cref="FinishQuickConnectAsync"/> can follow</returns>
    /// <exception cref="ControlException">
    /// The server no longer has it: <c>jellyfin_code_expired</c>, or the administrator turned it off:
    /// <c>jellyfin_quick_connect_off</c>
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
    /// The server no longer has it: <c>jellyfin_code_expired</c>, or the administrator turned it off:
    /// <c>jellyfin_quick_connect_off</c>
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
                    throw ControlException.WithCode(
                        JellyfinSourceProvider.SourceKind,
                        "version_unsupported",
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
    private static Task<T> AskQuickConnectAsync<T>(
        JellyfinServer server,
        Func<JellyfinClient, CancellationToken, Task<T>> ask,
        CancellationToken cancellationToken) =>
        AskAsync(
            server,
            null,
            (client, token) => ServerCalls.AskCodeAsync(
                JellyfinSourceProvider.SourceKind, WhileOnAsync(ask(client, token))),
            cancellationToken);

    /// <summary>
    /// Runs a request of a Quick Connect, which the server refuses while the administrator keeps it turned off
    /// </summary>
    /// <typeparam name="T">The type of the answer</typeparam>
    /// <param name="request">The request</param>
    /// <returns>The answer</returns>
    /// <exception cref="ControlException">It is turned off: <c>jellyfin_quick_connect_off</c></exception>
    private static async Task<T> WhileOnAsync<T>(Task<T> request)
    {
        try
        {
            return await request;
        }
        catch (HttpRequestException error)
        {
            if (error.StatusCode != HttpStatusCode.Unauthorized)
                throw;

            throw ControlException.WithCode(JellyfinSourceProvider.SourceKind, "quick_connect_off", error);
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
    /// <param name="sender">Unused: the server tells its address, which may be the one of a proxy</param>
    /// <returns>The server; <see langword="null"/> when the answer is of something else</returns>
    private static FoundServer? ServerOf(ReadOnlySpan<byte> answer, IPAddress sender)
    {
        try
        {
            JellyfinAnnouncement? told = JsonSerializer.Deserialize(
                answer, JellyfinJsonContext.Default.JellyfinAnnouncement);
            return told?.Id is string id && Uri.TryCreate(told.Address, UriKind.Absolute, out Uri? address)
                && ServerAddress.Problem(address, null) is null
                ? new FoundServer(id, told.Name ?? address.Host, address)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// The search of the servers of the network. A server in a container without a published address answers with one
    /// only the container knows.
    /// </summary>
    public static ServerSearch Search { get; } =
        new ServerSearch(7359, "Who is JellyfinServer?"u8.ToArray(), ServerOf);

    #endregion
}

/// <summary>
/// A login the user approves on another device
/// </summary>
/// <param name="Secret">What the login goes on with, which is not shown</param>
/// <param name="Code">The code the user types on the other device</param>
public sealed record QuickConnect(string Secret, string Code);
