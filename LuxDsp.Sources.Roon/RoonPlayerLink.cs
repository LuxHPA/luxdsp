// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Control;
using LuxHPA.RoonBroker;

namespace LuxDsp.Sources.Roon;

/// <summary>
/// A LuxDSP player known to the control of Roon, which sends the volumes the player takes on its device to Roon as the
/// volume of the endpoint of its device. Roon answers a volume that changes the one of the endpoint with one volume on
/// the stream, of the gain of volume 0 while the endpoint is muted, and a volume equal to the one of the endpoint with
/// none, so such a volume is not sent.
/// </summary>
internal sealed class RoonPlayerLink : PlayerLink
{
    #region Fields

    /// <summary>
    /// The control that reaches the endpoint
    /// </summary>
    private readonly RoonPlayerControl _control;

    /// <summary>
    /// The key of the device of the player
    /// </summary>
    private readonly RoonDeviceKey _key;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts sending the volumes of <paramref name="player"/> through <paramref name="control"/>
    /// </summary>
    /// <param name="control">The control that reaches the endpoint</param>
    /// <param name="player">The player</param>
    /// <param name="key">The key of the device of the player</param>
    /// <param name="closed">Called once when the link is disposed</param>
    /// <param name="logger">The log of the volumes sent</param>
    public RoonPlayerLink(RoonPlayerControl control, PlayerIdentity player, RoonDeviceKey key, Action closed, ILogger logger)
        : base("Roon", player, closed, logger)
    {
        this._control = control;
        this._key = key;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override int? Send(int volume)
    {
        RoonPlayerControl.EndpointState endpoint = this._control.EndpointVolume(this._key);
        if (endpoint.Volume == volume || !this._control.DeviceConnected(this._key))
            return null;

        this.Queue(volume);
        return endpoint.Muted ? 0 : volume;
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override Task SendVolumeAsync(int volume) => this._control.SetEndpointVolumeAsync(this._key, volume);

    /// <inheritdoc/>
    /// <remarks>
    /// None while the device of the player is not connected to Roon, as while the player is paused or reconnects, since
    /// Roon then has no endpoint to take the volume
    /// </remarks>
    protected override string? FailureOf(ControlException error)
    {
        if (error.Kind == ControlErrorKind.Unavailable)
            return "roon_unreachable";

        return this._control.DeviceConnected(this._key) ? "roon_volume_not_sent" : null;
    }

    #endregion
}
