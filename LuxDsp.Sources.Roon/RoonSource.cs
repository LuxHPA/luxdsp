// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Control;
using LuxDsp.Transports.Raat;
using LuxDsp.Transports.SlimProto;
using LuxHPA.RoonBroker;

namespace LuxDsp.Sources.Roon;

/// <summary>
/// A running Roon: its players take the stream over SlimProto as Squeezebox devices or over RAAT as audio devices of
/// the Core. The control, when the settings have one, knows the players by those devices.
/// </summary>
internal sealed class RoonSource : IControlSource, IPrivateZoneSource
{
    #region Fields

    /// <summary>
    /// Opens a session of the stream of a player
    /// </summary>
    private readonly Func<PlayerIdentity, CancellationToken, Task<Session>> _connect;

    /// <summary>
    /// The players as audio devices; <see langword="null"/> over SlimProto
    /// </summary>
    private readonly RaatServer? _raat;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts the source of <paramref name="settings"/>, whose control connects in the background
    /// </summary>
    /// <param name="settings">The settings, without a problem</param>
    /// <param name="slimProto">The stream of the players as Squeezebox devices</param>
    /// <param name="raat">The stream of the players as audio devices</param>
    /// <param name="devices">The players whose Roon device the control has set up</param>
    /// <param name="logger">The log of the control</param>
    public RoonSource(RoonSourceSettings settings, SlimProtoTransport slimProto, RaatTransport raat, IRoonDeviceRecords devices, ILogger logger)
    {
        TransportKind kind;
        Func<PlayerIdentity, RoonDeviceKey> keyOf;
        if (settings.Transport is SlimProtoSettings transport)
        {
            kind = SlimProtoTransport.Kind;
            keyOf = player => new RoonSqueezeboxKey(player.Mac.ToArray());
            SlimProtoServer server = new SlimProtoServer(settings.Host, transport.Port, this.VolumeCurve);
            this._connect = (player, cancellation) => slimProto.ConnectAsync(server, player, cancellation);
        }
        else
        {
            kind = RaatTransport.Kind;
            keyOf = player => new RoonRaatKey(raat.ServerId, RaatTransport.DeviceIdOf(player));
            this._raat = raat.Serve(settings.Host, this.VolumeCurve);
            this._connect = this._raat.ConnectAsync;
        }
        this.Control = settings.Control is RoonControlSettings control
            ? new RoonPlayerControl(settings.Host, Convert.FromHexString(control.ProfileId), kind, keyOf, player => this._raat?.SetDefaults(player), devices, logger)
            : null;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public ISourcePlayer Attach(PlayerIdentity player) =>
        new SourcePlayer(cancel => this._connect(player, cancel), this.Control?.Attach(player));

    /// <inheritdoc/>
    public bool? IsPrivate(string playerId) => this._raat?.IsPrivate(playerId);

    /// <inheritdoc/>
    public bool SetPrivate(string playerId, bool isPrivate) => this._raat?.SetPrivate(playerId, isPrivate) == true;

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (this._raat is not null)
            await this._raat.DisposeAsync();
        if (this.Control is not null)
            await this.Control.DisposeAsync();
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public string Kind => RoonSourceProvider.SourceKind;

    /// <inheritdoc/>
    public VolumeCurve VolumeCurve => RoonVolume.Squeezebox;

    /// <inheritdoc/>
    public IPlayerControl? Control { get; }

    #endregion
}
