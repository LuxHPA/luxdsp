// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Parameter = System.Collections.Generic.KeyValuePair<string, string>;

namespace LuxDsp.Sources.Plex;

/// <summary>
/// The addresses of <c>plex.tv</c>
/// </summary>
/// <param name="Site">The one of the PINs</param>
/// <param name="Clients">The one of the devices of an account</param>
internal sealed record PlexTvAddresses(Uri Site, Uri Clients)
{
    #region Properties

    /// <summary>
    /// The addresses of the service
    /// </summary>
    public static PlexTvAddresses Real { get; } =
        new PlexTvAddresses(new Uri("https://plex.tv/"), new Uri("https://clients.plex.tv/"));

    #endregion
}

/// <summary>
/// The interface of <c>plex.tv</c>, which knows the accounts and their servers
/// </summary>
internal sealed class PlexTv : PlexHttp
{
    #region Fields

    /// <summary>
    /// The addresses of the service
    /// </summary>
    private readonly PlexTvAddresses _addresses;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the client
    /// </summary>
    /// <param name="addresses">The addresses of the service</param>
    /// <param name="clientId">The id LuxDSP has among the devices of the account</param>
    /// <param name="accountToken">The token of the account; <see langword="null"/> before the login</param>
    public PlexTv(PlexTvAddresses addresses, string clientId, string? accountToken)
        : base("plex.tv", addresses.Site, clientId, ServerHttp.Create(null))
    {
        this._addresses = addresses;
        if (accountToken is not null)
            this.Http.DefaultRequestHeaders.Add(TokenHeader, accountToken);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Creates a PIN of four characters, to type at <c>plex.tv/link</c>
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The PIN</returns>
    public Task<PlexTvPin> CreatePinAsync(CancellationToken cancellationToken) =>
        this.AskAsync(HttpMethod.Post, "api/v2/pins", null, PlexJsonContext.Default.PlexTvPin, cancellationToken);

    /// <summary>
    /// A PIN as it is now
    /// </summary>
    /// <param name="id">The id of the PIN</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The PIN</returns>
    /// <exception cref="ControlException">It expired: <see cref="ControlErrorKind.NotFound"/></exception>
    public Task<PlexTvPin> GetPinAsync(long id, CancellationToken cancellationToken) =>
        this.GetAsync($"api/v2/pins/{id}", PlexJsonContext.Default.PlexTvPin, cancellationToken);

    /// <summary>
    /// The devices of the account, its own and those shared with it, with the addresses that have a certificate
    /// </summary>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The devices</returns>
    public Task<IReadOnlyList<PlexTvDevice>> GetDevicesAsync(CancellationToken cancellationToken) =>
        this.GetAsync(
            new Uri(this._addresses.Clients, "api/v2/resources").AbsoluteUri,
            PlexJsonContext.Default.IReadOnlyListPlexTvDevice,
            cancellationToken,
            new Parameter("includeHttps", "1"));

    /// <summary>
    /// The token of the account for a server among its devices
    /// </summary>
    /// <param name="serverId">The id of the server</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The token; <see langword="null"/> when the account does not have the server</returns>
    public async Task<string?> GetServerTokenAsync(string serverId, CancellationToken cancellationToken) =>
        (await this.GetDevicesAsync(cancellationToken))
        .FirstOrDefault(device => device.ClientIdentifier == serverId)?.AccessToken;

    #endregion
}
