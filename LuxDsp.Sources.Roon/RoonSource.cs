// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Control;
using LuxDsp.Transports.SlimProto;

namespace LuxDsp.Sources.Roon;

/// <summary>
/// A running Roon: its players take the stream over SlimProto as Squeezebox devices, and its control, when the
/// settings have one, takes their volumes
/// </summary>
internal sealed class RoonSource : IControlSource
{
    #region Fields

    /// <summary>
    /// The stream of the players
    /// </summary>
    private readonly SlimProtoTransport _slimProto;

    /// <summary>
    /// What SlimProto takes of the server
    /// </summary>
    private readonly SlimProtoServer _server;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts the source of <paramref name="settings"/>, whose control connects in the background
    /// </summary>
    /// <param name="settings">The settings, without a problem</param>
    /// <param name="slimProto">The stream of the players</param>
    /// <param name="devices">The players whose Roon device the control has set up</param>
    /// <param name="logger">The log of the control</param>
    public RoonSource(RoonSourceSettings settings, SlimProtoTransport slimProto, IRoonDeviceRecords devices, ILogger logger)
    {
        SlimProtoSettings transport = (SlimProtoSettings)settings.Transport;

        this._slimProto = slimProto;
        this._server = new SlimProtoServer(settings.Host, transport.Port, RoonVolume.Squeezebox);
        this.Control = settings.Control is RoonControlSettings control
            ? new RoonPlayerControl(settings.Host, Convert.FromHexString(control.ProfileId), devices, logger)
            : null;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public ISourcePlayer Attach(PlayerIdentity player) =>
        new SourcePlayer(cancel => this._slimProto.ConnectAsync(this._server, player, cancel), this.Control?.Attach(player));

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (this.Control is not null)
            await this.Control.DisposeAsync();
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public string Kind => RoonSourceProvider.SourceKind;

    /// <inheritdoc/>
    public VolumeCurve VolumeCurve => this._server.VolumeCurve;

    /// <inheritdoc/>
    public IPlayerControl? Control { get; }

    #endregion
}
