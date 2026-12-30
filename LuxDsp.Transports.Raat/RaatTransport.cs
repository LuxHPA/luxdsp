// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Sources;

namespace LuxDsp.Transports.Raat;

/// <summary>
/// The RAAT transport: LuxDSP shows its players to a Roon Core as audio devices, and the Core connects to them
/// </summary>
public sealed class RaatTransport
{
    #region Fields

    /// <summary>
    /// The logger of the endpoints
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// Held by the server whose endpoint is open: two endpoints would show the same devices twice
    /// </summary>
    private readonly SemaphoreSlim _endpoint = new SemaphoreSlim(1);

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the transport
    /// </summary>
    /// <param name="logger">The logger of the endpoints</param>
    public RaatTransport(ILogger logger)
    {
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The players for the Core at <paramref name="host"/>. Its endpoint opens with the first player, after the server
    /// opened before is disposed.
    /// </summary>
    /// <param name="host">The host of the Core, a name or an IPv4 address</param>
    /// <param name="volumeCurve">The curve that gives the gain of each volume the Core sets</param>
    /// <returns>The server, which the caller disposes</returns>
    public RaatServer Serve(string host, VolumeCurve volumeCurve) => new RaatServer(host, volumeCurve, this._endpoint, this._logger);

    #endregion

    #region Properties

    /// <summary>
    /// The kind of the transport, as the settings name it
    /// </summary>
    public static TransportKind Kind { get; } = new TransportKind("raat");

    #endregion
}
