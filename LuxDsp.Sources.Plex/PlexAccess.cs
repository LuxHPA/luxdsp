// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Plex;

/// <summary>
/// What the settings ask before they are saved: the login through a PIN of <c>plex.tv</c>, the servers of the account,
/// the address a server answers at, and its music libraries. Unless told otherwise the failures of a server are those
/// of <see cref="ServerCalls.AskAsync"/>, and <c>plex_version_unsupported</c> for a server that is too old; those of
/// <c>plex.tv</c> begin with <c>plex_tv</c>.
/// </summary>
public sealed class PlexAccess
{
    #region Constants

    /// <summary>
    /// What the codes of the failures of <c>plex.tv</c> begin with
    /// </summary>
    private const string PlexTvKind = "plex_tv";

    #endregion

    #region Static fields

    /// <summary>
    /// How long an address of a server is waited for: one of another network may never answer
    /// </summary>
    private static readonly TimeSpan s_connectTime = TimeSpan.FromSeconds(4);

    #endregion

    #region Fields

    /// <summary>
    /// The id LuxDSP has among the devices of the account
    /// </summary>
    private readonly string _clientId;

    /// <summary>
    /// The addresses of <c>plex.tv</c>
    /// </summary>
    private readonly PlexTvAddresses _plexTv;

    #endregion

    #region Constructor

    /// <summary>
    /// Asks as a device of the account
    /// </summary>
    /// <param name="clientId">
    /// The id of the device, the same at every login: another one adds a device to the account
    /// </param>
    public PlexAccess(string clientId) : this(clientId, PlexTvAddresses.Real)
    {
    }

    /// <summary>
    /// Asks other addresses of <c>plex.tv</c>
    /// </summary>
    /// <param name="clientId">The id of the device</param>
    /// <param name="plexTv">The addresses of <c>plex.tv</c></param>
    internal PlexAccess(string clientId, PlexTvAddresses plexTv)
    {
        this._clientId = clientId;
        this._plexTv = plexTv;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Starts a login the user approves at <c>plex.tv</c>, where they type the code
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The PIN, which <c>plex.tv</c> keeps for some minutes</returns>
    public async Task<PlexPin> StartPinAsync(CancellationToken cancellationToken)
    {
        PlexTvPin pin = await this.AskPlexTvAsync(
            null, (plexTv, token) => plexTv.CreatePinAsync(token), cancellationToken);
        return new PlexPin(pin.Id, pin.Code, new Uri($"https://plex.tv/link/?pin={Uri.EscapeDataString(pin.Code)}"));
    }

    /// <summary>
    /// Whether the user approved a PIN, to ask every few seconds
    /// </summary>
    /// <param name="id">The <see cref="PlexPin.Id"/></param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The token of the account; <see langword="null"/> until the user approves</returns>
    /// <exception cref="ControlException"><c>plex.tv</c> no longer has it: <c>plex_pin_expired</c></exception>
    public async Task<string?> FinishPinAsync(long id, CancellationToken cancellationToken)
    {
        try
        {
            PlexTvPin pin = await this.AskPlexTvAsync(
                null, (plexTv, token) => plexTv.GetPinAsync(id, token), cancellationToken);
            return string.IsNullOrEmpty(pin.AuthToken) ? null : pin.AuthToken;
        }
        catch (ControlException error)
        {
            if (error.Kind != ControlErrorKind.NotFound)
                throw;

            throw new ControlException(ControlErrorKind.Unavailable, "plex_pin_expired", error);
        }
    }

    /// <summary>
    /// The servers of an account, its own and those shared with it
    /// </summary>
    /// <param name="accountToken">The token of <see cref="FinishPinAsync"/></param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The servers, by name</returns>
    /// <exception cref="ControlException">
    /// The account no longer takes the token: <c>plex_tv_credentials_refused</c>, for which a new PIN is needed
    /// </exception>
    public async Task<IReadOnlyList<PlexAccountServer>> GetServersAsync(
        string accountToken, CancellationToken cancellationToken)
    {
        IReadOnlyList<PlexTvDevice> servers = await this.AskPlexTvAsync(
            accountToken, (plexTv, token) => plexTv.GetServersAsync(token), cancellationToken);
        return
        [
            .. from server in servers
               where server.AccessToken is not null
               orderby server.Name.ToUpperInvariant()
               select new PlexAccountServer(
                   server.ClientIdentifier,
                   server.Name,
                   server.Owned,
                   new PlexLogin(accountToken, server.AccessToken!),
                   AddressesOf(server)),
        ];
    }

    /// <summary>
    /// Finds the address a server of the account answers at: those of its network first, then those from outside, and
    /// last the ones through the servers of Plex, which are slow
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="acceptedCertificate">
    /// The <see cref="CertificateFingerprint"/> of the certificate to accept although this machine does not recognise
    /// it; <see langword="null"/> for none
    /// </param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The server to save</returns>
    public async Task<PlexServer> ConnectAsync(
        PlexAccountServer server, string? acceptedCertificate, CancellationToken cancellationToken)
    {
        List<ControlException> failures = new List<ControlException>();
        foreach (IGrouping<PlexReach, PlexAddress> reach in server.Addresses
            .GroupBy(address => address.Reach)
            .OrderBy(reach => reach.Key))
        {
            IReadOnlyList<(PlexServer? Found, ControlException? Failure)> answers = await LibraryLists.EachAsync(
                [.. reach],
                (address, token) => this.TryAsync(server.Id, address.Address, acceptedCertificate, token),
                cancellationToken);
            if (answers.FirstOrDefault(answer => answer.Found is not null).Found is PlexServer found)
                return found with { Name = server.Name };

            failures.AddRange(answers.Select(answer => answer.Failure).OfType<ControlException>());
        }

        // Of all the reasons, the user can act on a certificate and on an old server
        throw failures.FirstOrDefault(failure => failure.Message != "plex_unreachable")
            ?? failures.FirstOrDefault()
            ?? new ControlException(ControlErrorKind.Unavailable, "plex_unreachable");
    }

    /// <summary>
    /// Recognises the server at an address, with or without an account
    /// </summary>
    /// <param name="address">The address</param>
    /// <param name="acceptedCertificate">As in <see cref="ConnectAsync"/></param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The server to save</returns>
    public async Task<PlexServer> GetServerAsync(
        Uri address, string? acceptedCertificate, CancellationToken cancellationToken)
    {
        PlexServer server = new PlexServer(address, acceptedCertificate, "", "", this._clientId);
        PlexContainer identity = await this.AskAsync(
            server, null, (client, token) => client.GetIdentityAsync(token), cancellationToken);
        if (PlexClient.VersionProblem(identity) is string problem)
            throw new ControlException(
                ControlErrorKind.Unavailable, "plex_version_unsupported", new NotSupportedException(problem));

        return server with { Id = identity.MachineIdentifier ?? "" };
    }

    /// <summary>
    /// Reads the music libraries of a server
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="login">The access to it; <see langword="null"/> for a server without an account</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The libraries the account has access to</returns>
    public Task<IReadOnlyList<MusicFolder>> ReadMusicFoldersAsync(
        PlexServer server, PlexLogin? login, CancellationToken cancellationToken) =>
        this.AskAsync<IReadOnlyList<MusicFolder>>(
            server,
            login,
            async (client, token) =>
                [.. (await client.GetMusicLibrariesAsync(token)).Select(PlexLibrary.FolderOf)],
            cancellationToken);

    #endregion

    #region Private methods

    /// <summary>
    /// Asks <c>plex.tv</c> something
    /// </summary>
    /// <typeparam name="T">The answer</typeparam>
    /// <param name="accountToken">The token of the account; <see langword="null"/> before the login</param>
    /// <param name="ask">The request</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The answer</returns>
    private async Task<T> AskPlexTvAsync<T>(
        string? accountToken, Func<PlexTv, CancellationToken, Task<T>> ask, CancellationToken cancellationToken)
    {
        using PlexTv plexTv = new PlexTv(this._plexTv, this._clientId, accountToken);
        return await ServerCalls.AskAsync(PlexTvKind, token => ask(plexTv, token), cancellationToken);
    }

    /// <summary>
    /// Asks a server something
    /// </summary>
    /// <typeparam name="T">The answer</typeparam>
    /// <param name="server">The server</param>
    /// <param name="login">The access to it; <see langword="null"/> for none</param>
    /// <param name="ask">The request</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The answer</returns>
    private async Task<T> AskAsync<T>(
        PlexServer server,
        PlexLogin? login,
        Func<PlexClient, CancellationToken, Task<T>> ask,
        CancellationToken cancellationToken)
    {
        using PlexClient client = new PlexClient(server, login, this._plexTv);
        return await ServerCalls.AskAsync(
            PlexSourceProvider.SourceKind, token => ask(client, token), cancellationToken);
    }

    /// <summary>
    /// Asks an address whether a server is there
    /// </summary>
    /// <param name="id">The id of the server</param>
    /// <param name="address">The address</param>
    /// <param name="acceptedCertificate">As in <see cref="ConnectAsync"/></param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The server, or why it is not there</returns>
    private async Task<(PlexServer? Found, ControlException? Failure)> TryAsync(
        string id, Uri address, string? acceptedCertificate, CancellationToken cancellationToken)
    {
        using CancellationTokenSource time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(s_connectTime);
        try
        {
            PlexServer found = await this.GetServerAsync(address, acceptedCertificate, time.Token);
            return (found.Id == id ? found : null, null);
        }
        catch (ControlException failure)
        {
            return (null, failure);
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (null, null);
        }
    }

    /// <summary>
    /// The addresses of a server. The name <c>plex.tv</c> gives an address of the network of the server may not be
    /// resolved there, as some routers refuse names of private addresses: the bare address follows it, for a server
    /// that takes it.
    /// </summary>
    /// <param name="server">The server</param>
    /// <returns>The addresses</returns>
    private static IReadOnlyList<PlexAddress> AddressesOf(PlexTvDevice server)
    {
        IEnumerable<PlexTvConnection> connections = server.Connections ?? [];
        IEnumerable<PlexAddress> named = connections.Select(connection => new PlexAddress(
            new Uri(connection.Uri),
            connection.Relay ? PlexReach.Relayed : connection.Local ? PlexReach.Local : PlexReach.Remote));
        IEnumerable<PlexAddress> bare = connections
            .Where(connection => connection.Local && !connection.Relay && !server.HttpsRequired)
            .Select(connection => new PlexAddress(
                new UriBuilder(Uri.UriSchemeHttp, connection.Address, connection.Port).Uri, PlexReach.Local));
        return [.. named.Concat(bare).Distinct()];
    }

    #endregion
}

/// <summary>
/// A login the user approves at <c>plex.tv</c>
/// </summary>
/// <param name="Id">What the login goes on with</param>
/// <param name="Code">The code the user types</param>
/// <param name="Link">The page with the code already typed</param>
public sealed record PlexPin(long Id, string Code, Uri Link);

/// <summary>
/// A server of an account
/// </summary>
/// <param name="Id">The id of the server</param>
/// <param name="Name">Its name</param>
/// <param name="Owned">Whether it is of the account, and not shared with it</param>
/// <param name="Login">The access of the account to it</param>
/// <param name="Addresses">Where it may answer</param>
public sealed record PlexAccountServer(
    string Id, string Name, bool Owned, PlexLogin Login, IReadOnlyList<PlexAddress> Addresses);

/// <summary>
/// An address of a server
/// </summary>
/// <param name="Address">The address</param>
/// <param name="Reach">Where it is reached from</param>
public sealed record PlexAddress(Uri Address, PlexReach Reach);

/// <summary>
/// Where an address of a server is reached from, the best first
/// </summary>
public enum PlexReach
{
    /// <summary>
    /// The network of the server
    /// </summary>
    Local,

    /// <summary>
    /// The internet
    /// </summary>
    Remote,

    /// <summary>
    /// Anywhere, through the servers of Plex
    /// </summary>
    Relayed,
}
