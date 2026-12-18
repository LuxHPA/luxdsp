// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Control;
using System.Threading.Channels;

namespace LuxDsp.Sources.Roon;

/// <summary>
/// A LuxDSP player known to the control of Roon, which sends the volumes the player takes on its device to Roon as the
/// volume of the endpoint of its Squeezebox device. Roon answers a volume that changes the one of the endpoint with one
/// <c>audg</c>, of the gain of volume 0 while the endpoint is muted, and a volume equal to the one of the endpoint with
/// none, so such a volume is not sent. A volume waiting to be sent gives way to a newer one. Disposing stops the sending
/// once the volume already queued is sent.
/// </summary>
internal sealed partial class RoonPlayerLink : IPlayerLink
{
    #region Fields

    /// <summary>
    /// The control that reaches the endpoint
    /// </summary>
    private readonly RoonPlayerControl _control;

    /// <summary>
    /// The MAC address of the player on SlimProto
    /// </summary>
    private readonly byte[] _mac;

    /// <summary>
    /// Called once when the link is disposed
    /// </summary>
    private readonly Action _closed;

    /// <summary>
    /// The volume waiting to be sent
    /// </summary>
    private readonly Channel<int> _volumes = Channel.CreateBounded<int>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    /// <summary>
    /// Whether the link was disposed
    /// </summary>
    private int _disposed;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts sending the volumes of <paramref name="player"/> through <paramref name="control"/>
    /// </summary>
    /// <param name="control">The control that reaches the endpoint</param>
    /// <param name="player">The player</param>
    /// <param name="mac">The MAC address of the player on SlimProto</param>
    /// <param name="closed">Called once when the link is disposed</param>
    /// <param name="logger">The log of the volumes sent</param>
    public RoonPlayerLink(RoonPlayerControl control, PlayerIdentity player, byte[] mac, Action closed, ILogger logger)
    {
        this._control = control;
        this._mac = mac;
        this._closed = closed;
        _ = Task.Run(() => this.SendVolumesAsync(player, logger));
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public int? Send(int volume)
    {
        RoonPlayerControl.EndpointState endpoint = this._control.EndpointVolume(this._mac);
        if (endpoint.Volume == volume || !this._control.SqueezeboxConnected(this._mac))
            return null;

        this._volumes.Writer.TryWrite(volume);
        return endpoint.Muted ? 0 : volume;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref this._disposed, 1) == 1)
            return;

        this._volumes.Writer.TryComplete();
        this._closed();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The reason Roon did not take a volume, for <see cref="Failure"/>: none while the Squeezebox of the player is not
    /// connected to Roon, as while the player is paused or reconnects, since Roon then has no endpoint to take it and
    /// sends its own volume once the Squeezebox connects
    /// </summary>
    /// <param name="kind">How the request failed</param>
    /// <param name="squeezeboxConnected">Whether the Squeezebox of the player is connected to Roon</param>
    /// <returns><c>roon_unreachable</c>, <c>roon_volume_not_sent</c>, or <see langword="null"/></returns>
    private static string? FailureOf(ControlErrorKind kind, bool squeezeboxConnected)
    {
        if (kind == ControlErrorKind.Unavailable)
            return "roon_unreachable";

        return squeezeboxConnected ? "roon_volume_not_sent" : null;
    }

    /// <summary>
    /// Sends the volumes queued to the endpoint until the link is disposed, publishing on <see cref="Failure"/> the
    /// reason of a volume Roon did not take, and clearing it once Roon takes one
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="logger">The log of the volumes sent</param>
    /// <returns>A task that completes once the volumes are drained after the link is disposed</returns>
    private async Task SendVolumesAsync(PlayerIdentity player, ILogger logger)
    {
        await foreach (int volume in this._volumes.Reader.ReadAllAsync())
        {
            try
            {
                await this._control.SetEndpointVolumeAsync(this._mac, volume);
                LogVolumeSent(logger, player.Id, volume);
                if (this.Failure.Current.Value is not null)
                    this.Failure.Publish(null);
            }
            catch (ControlException error)
            {
                LogVolumeNotSent(logger, player.Id, volume, error.Message);
                this.Failure.Publish(FailureOf(error.Kind, this._control.SqueezeboxConnected(this._mac)));
            }
        }
    }

    /// <summary>
    /// Logs a volume Roon took
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The player</param>
    /// <param name="volume">The volume, 0 to 100</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "volume sent to Roon player_id={PlayerId} volume={Volume}")]
    private static partial void LogVolumeSent(ILogger logger, string playerId, int volume);

    /// <summary>
    /// Logs a volume Roon did not take
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The player</param>
    /// <param name="volume">The volume, 0 to 100</param>
    /// <param name="error">Why the request failed</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "volume not sent to Roon player_id={PlayerId} volume={Volume} error={Error}")]
    private static partial void LogVolumeNotSent(ILogger logger, string playerId, int volume, string error);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public Watch<string?> Failure { get; } = new Watch<string?>(null);

    #endregion
}
