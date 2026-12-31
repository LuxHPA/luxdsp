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
/// none, so such a volume is not sent. A volume sent changes the endpoint only once Roon shows it there: until then a
/// volume equal to the one the endpoint still shows is sent too, as Roon would otherwise end on the one sent before.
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

    /// <summary>
    /// Serializes the access to <see cref="_sent"/>
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The last volume sent, <see langword="null"/> once the endpoint showed it or Roon did not take it
    /// </summary>
    private int? _sent;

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
        if (!this._control.DeviceConnected(this._key))
            return null;

        lock (this._gate)
        {
            if (this._sent == endpoint.Volume)
                this._sent = null;
            if (this._sent is null && endpoint.Volume == volume)
                return null;
            this._sent = volume;
        }
        this.Queue(volume);
        return endpoint.Muted ? 0 : volume;
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async Task SendVolumeAsync(int volume)
    {
        try
        {
            await this._control.SetEndpointVolumeAsync(this._key, volume);
        }
        catch (ControlException)
        {
            lock (this._gate)
            {
                if (this._sent == volume)
                    this._sent = null;
            }
            throw;
        }
    }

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
