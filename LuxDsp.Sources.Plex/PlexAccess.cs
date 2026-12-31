// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Net;
using System.Text;

namespace LuxDsp.Sources.Plex;

/// <summary>
/// What the settings ask before they are saved: the servers of the network and of an account, the server at an address,
/// the login to it through a PIN of <c>plex.tv</c>, and its music libraries. Unless told otherwise the failures of a
/// server are those of <see cref="ServerCalls.AskAsync"/>, and <c>plex_version_unsupported</c> for a server that is too
/// old; those of <c>plex.tv</c> begin with <c>plex_tv</c>.
/// </summary>
public sealed class PlexAccess
{
    #region Constants

    /// <summary>
    /// What the codes of the failures of <c>plex.tv</c> begin with
    /// </summary>
    private const string PlexTvKind = "plex_tv";

    /// <summary>
    /// The reason of an account without the server
    /// </summary>
    private const string NotInAccount = "server_not_in_account";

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
    /// <exception cref="ControlException"><c>plex.tv</c> no longer has it: <c>plex_code_expired</c></exception>
    public async Task<string?> FinishPinAsync(long id, CancellationToken cancellationToken)
    {
        PlexTvPin pin = await this.AskPlexTvAsync(
            null,
            (plexTv, token) => ServerCalls.AskCodeAsync(PlexSourceProvider.SourceKind, plexTv.GetPinAsync(id, token)),
            cancellationToken);
        return string.IsNullOrEmpty(pin.AuthToken) ? null : pin.AuthToken;
    }

    /// <summary>
    /// The servers of an account, its own and those shared with it, to choose one with <see cref="ChooseServerAsync"/>
    /// </summary>
    /// <param name="accountToken">The token of <see cref="FinishPinAsync"/></param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The servers, by name, each at the first of the addresses to try</returns>
    public async Task<IReadOnlyList<FoundServer>> GetServersAsync(
        string accountToken, CancellationToken cancellationToken)
    {
        IReadOnlyList<PlexTvDevice> servers = await this.ReadServersAsync(accountToken, cancellationToken);
        return
        [
            .. servers
                .OrderBy(server => server.Name, StringComparer.OrdinalIgnoreCase)
                .Select(server => new FoundServer(server.ClientIdentifier, server.Name, server.Addresses[0])),
        ];
    }

    /// <summary>
    /// Reaches a server chosen among those of an account, before <see cref="LogInAsync"/>
    /// </summary>
    /// <param name="address">Its address in <see cref="GetServersAsync"/></param>
    /// <param name="acceptedCertificate">The certificate to accept, as in <see cref="GetServerAsync"/></param>
    /// <param name="accountToken">The token of <see cref="FinishPinAsync"/></param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The server to save, with all of its addresses</returns>
    /// <exception cref="ControlException">
    /// The account has no server at the address: <c>plex_server_not_in_account</c>
    /// </exception>
    public async Task<PlexServer> ChooseServerAsync(
        Uri address, string? acceptedCertificate, string accountToken, CancellationToken cancellationToken)
    {
        IReadOnlyList<PlexTvDevice> servers = await this.ReadServersAsync(accountToken, cancellationToken);
        PlexTvDevice chosen = servers.FirstOrDefault(server => server.Addresses.Contains(address))
            ?? throw ControlException.WithCode(PlexSourceProvider.SourceKind, NotInAccount);
        PlexServer server = new PlexServer(address, acceptedCertificate, chosen.ClientIdentifier, this._clientId)
        {
            OtherAddresses = [.. chosen.Addresses.Except([address])],
        };
        return await this.ReachServerAsync(server, cancellationToken);
    }

    /// <summary>
    /// Logs an account in to a server
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="accountToken">The token of <see cref="FinishPinAsync"/></param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The login to save</returns>
    /// <exception cref="ControlException">
    /// The server is not among those of the account, its own and those shared with it:
    /// <c>plex_server_not_in_account</c>
    /// </exception>
    public async Task<PlexLogin> LogInAsync(
        PlexServer server, string accountToken, CancellationToken cancellationToken)
    {
        string? serverToken = await this.AskPlexTvAsync(
            accountToken, (plexTv, token) => plexTv.GetServerTokenAsync(server.Id, token), cancellationToken);
        return serverToken is not null
            ? new PlexLogin(accountToken, serverToken)
            : throw ControlException.WithCode(PlexSourceProvider.SourceKind, NotInAccount);
    }

    /// <summary>
    /// Recognises the server at an address, which tells anyone who it is
    /// </summary>
    /// <param name="address">The address</param>
    /// <param name="acceptedCertificate">
    /// The <see cref="CertificateFingerprint"/> of the certificate to accept although this machine does not recognise
    /// it; <see langword="null"/> for none
    /// </param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The server to save</returns>
    public Task<PlexServer> GetServerAsync(
        Uri address, string? acceptedCertificate, CancellationToken cancellationToken) =>
        this.ReachServerAsync(new PlexServer(address, acceptedCertificate, "", this._clientId), cancellationToken);

    /// <summary>
    /// Checks that a server answers at one of its addresses
    /// </summary>
    /// <param name="server">The server, whose id is empty while it is not known</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The server to save, with its id</returns>
    public async Task<PlexServer> ReachServerAsync(PlexServer server, CancellationToken cancellationToken)
    {
        PlexContainer identity = await this.AskAsync(
            server, null, (client, token) => client.ReachAsync(token), cancellationToken);
        if (PlexClient.VersionProblem(identity) is string problem)
            throw ControlException.WithCode(
                PlexSourceProvider.SourceKind, "version_unsupported", new NotSupportedException(problem));

        return server with { Id = identity.MachineIdentifier ?? "" };
    }

    /// <summary>
    /// Reads the music libraries of a server
    /// </summary>
    /// <param name="server">The server</param>
    /// <param name="login">The access to it</param>
    /// <param name="cancellationToken">Stops the requests</param>
    /// <returns>The libraries the account has access to</returns>
    public Task<IReadOnlyList<MusicFolder>> ReadMusicFoldersAsync(
        PlexServer server, PlexLogin login, CancellationToken cancellationToken) =>
        this.AskAsync<IReadOnlyList<MusicFolder>>(
            server,
            login,
            async (client, token) =>
            {
                await client.ReachAsync(token);
                return [.. (await client.GetMusicLibrariesAsync(token)).Select(PlexLibrary.FolderOf)];
            },
            cancellationToken);

    #endregion

    #region Private methods

    /// <summary>
    /// Reads the servers of an account that have an address
    /// </summary>
    /// <param name="accountToken">The token of the account</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The servers</returns>
    private async Task<IReadOnlyList<PlexTvDevice>> ReadServersAsync(
        string accountToken, CancellationToken cancellationToken)
    {
        IReadOnlyList<PlexTvDevice> devices = await this.AskPlexTvAsync(
            accountToken, (plexTv, token) => plexTv.GetDevicesAsync(token), cancellationToken);
        return
        [
            .. devices.Where(device => device.Provides.Split(',').Contains("server") && device.Addresses.Count > 0),
        ];
    }

    /// <summary>
    /// Asks <c>plex.tv</c> something. A certificate refused is not told with its fingerprint, as the one the user can
    /// accept is of the server.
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
        try
        {
            return await ServerCalls.AskAsync(PlexTvKind, token => ask(plexTv, token), cancellationToken);
        }
        catch (ControlException error)
        {
            if (error.GetBaseException() is not CertificateRefusedException)
                throw;

            throw ControlException.WithCode(PlexTvKind, error.Reason!);
        }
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
    /// The server of an answer to a search
    /// </summary>
    /// <param name="answer">The answer, with a header on each line after the first</param>
    /// <param name="sender">The address of the server</param>
    /// <returns>The server; <see langword="null"/> when the answer is of something else</returns>
    private static FoundServer? ServerOf(ReadOnlySpan<byte> answer, IPAddress sender)
    {
        ILookup<string, string> told = Encoding.UTF8.GetString(answer)
            .Split("\r\n")
            .Select(line => line.Split(": ", 2))
            .Where(header => header.Length == 2)
            .ToLookup(header => header[0], header => header[1]);
        return told["Content-Type"].Contains("plex/media-server")
            && told["Resource-Identifier"].FirstOrDefault() is string id
            && ushort.TryParse(told["Port"].FirstOrDefault(), out ushort port)
            ? new FoundServer(
                id, told["Name"].FirstOrDefault() ?? $"{sender}", new Uri($"http://{sender}:{port}"))
            : null;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The search of the servers of the network
    /// </summary>
    public static ServerSearch Search { get; } =
        new ServerSearch(32414, "M-SEARCH * HTTP/1.0"u8.ToArray(), ServerOf);

    #endregion
}

/// <summary>
/// A login the user approves at <c>plex.tv</c>
/// </summary>
/// <param name="Id">What the login goes on with</param>
/// <param name="Code">The code the user types</param>
/// <param name="Link">The page with the code already typed</param>
public sealed record PlexPin(long Id, string Code, Uri Link);
