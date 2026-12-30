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
    /// Where the devices are kept
    /// </summary>
    private readonly IRaatDeviceRecords _devices;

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
    /// <param name="serverId">The identity of this installation of LuxDSP, the same at every start</param>
    /// <param name="devices">Where the devices are kept</param>
    /// <param name="logger">The logger of the endpoints</param>
    public RaatTransport(Guid serverId, IRaatDeviceRecords devices, ILogger logger)
    {
        this.ServerId = serverId;
        this._devices = devices;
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
    public RaatServer Serve(string host, VolumeCurve volumeCurve) =>
        new RaatServer(this.ServerId, host, volumeCurve, this._devices, this._endpoint, this._logger);

    /// <summary>
    /// The id of the device of a player, from its MAC
    /// </summary>
    /// <param name="player">The player</param>
    /// <returns>The id</returns>
    public static Guid DeviceIdOf(PlayerIdentity player) => new Guid(0, 0, 0, [0, 0, .. player.Mac.ToArray()]);

    #endregion

    #region Properties

    /// <summary>
    /// The identity of this installation of LuxDSP, by which a Core knows its devices
    /// </summary>
    public Guid ServerId { get; }

    /// <summary>
    /// The kind of the transport, as the settings name it
    /// </summary>
    public static TransportKind Kind { get; } = new TransportKind("raat");

    #endregion
}
