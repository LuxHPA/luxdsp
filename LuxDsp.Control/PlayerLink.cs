// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Sources;
using System.Threading.Channels;

namespace LuxDsp.Control;

/// <summary>
/// A LuxDSP player known to the control of a music server, which sends the volumes the player takes on its device to
/// the music server one at a time. A volume waiting to be sent gives way to a newer one, so the music server gets the
/// latest volume without a backlog. Disposing stops the sending once the volume already queued is sent.
/// </summary>
public abstract partial class PlayerLink : IPlayerLink
{
    #region Fields

    /// <summary>
    /// The volume waiting to be sent
    /// </summary>
    private readonly Channel<int> _volumes = Channel.CreateBounded<int>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    /// <summary>
    /// Called once when the link is disposed
    /// </summary>
    private readonly Action _closed;

    /// <summary>
    /// Whether the link was disposed
    /// </summary>
    private int _disposed;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts sending the volumes of <paramref name="player"/>, the first once <see cref="Send"/> queues it
    /// </summary>
    /// <param name="musicServer">The name of the music server in the log</param>
    /// <param name="player">The player</param>
    /// <param name="closed">Called once when the link is disposed</param>
    /// <param name="logger">The log of the volumes sent</param>
    protected PlayerLink(string musicServer, PlayerIdentity player, Action closed, ILogger logger)
    {
        this._closed = closed;
        _ = Task.Run(() => this.SendVolumesAsync(musicServer, player.Id, logger));
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public abstract int? Send(int volume);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref this._disposed, 1) == 1)
            return;

        this._volumes.Writer.TryComplete();
        this._closed();
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// Queues a volume to be sent, in place of the one still waiting
    /// </summary>
    /// <param name="volume">The volume, 0 to 100</param>
    protected void Queue(int volume) => this._volumes.Writer.TryWrite(volume);

    /// <summary>
    /// Sends a volume to the music server
    /// </summary>
    /// <param name="volume">The volume, 0 to 100</param>
    /// <returns>A task that completes once the music server took the volume</returns>
    /// <exception cref="ControlException">The music server did not take the volume</exception>
    protected abstract Task SendVolumeAsync(int volume);

    /// <summary>
    /// The code for <see cref="Failure"/> of a volume the music server did not take
    /// </summary>
    /// <param name="error">Why the music server did not take it</param>
    /// <returns>The code; <see langword="null"/> when there is nothing to tell</returns>
    protected abstract string? FailureOf(ControlException error);

    #endregion

    #region Private methods

    /// <summary>
    /// Sends each volume queued until the link is disposed; a volume not sent is logged and published as
    /// <see cref="Failure"/>, which the next volume sent clears
    /// </summary>
    /// <param name="musicServer">The name of the music server in the log</param>
    /// <param name="playerId">The id of the player</param>
    /// <param name="logger">The log of the volumes sent</param>
    /// <returns>A task that completes once the volumes are drained after the link is disposed</returns>
    private async Task SendVolumesAsync(string musicServer, string playerId, ILogger logger)
    {
        await foreach (int volume in this._volumes.Reader.ReadAllAsync())
        {
            try
            {
                await this.SendVolumeAsync(volume);
                LogVolumeSent(logger, musicServer, playerId, volume);
                if (this.Failure.Current.Value is not null)
                    this.Failure.Publish(null);
            }
            catch (ControlException error)
            {
                LogVolumeNotSent(logger, musicServer, playerId, volume, error.Message);
                this.Failure.Publish(this.FailureOf(error));
            }
        }
    }

    /// <summary>
    /// Logs a volume the music server took
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="musicServer">The name of the music server</param>
    /// <param name="playerId">The player</param>
    /// <param name="volume">The volume, 0 to 100</param>
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "volume sent to {MusicServer} player_id={PlayerId} volume={Volume}")]
    private static partial void LogVolumeSent(ILogger logger, string musicServer, string playerId, int volume);

    /// <summary>
    /// Logs a volume the music server did not take
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="musicServer">The name of the music server</param>
    /// <param name="playerId">The player</param>
    /// <param name="volume">The volume, 0 to 100</param>
    /// <param name="error">Why the request failed</param>
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "volume not sent to {MusicServer} player_id={PlayerId} volume={Volume} error={Error}")]
    private static partial void LogVolumeNotSent(
        ILogger logger, string musicServer, string playerId, int volume, string error);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public Watch<string?> Failure { get; } = new Watch<string?>(null);

    #endregion
}
