// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Threading.Channels;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// A LuxDSP player known to the control of LMS, which sends the volumes the player takes on its device to LMS with
/// <c>mixer volume</c>. LMS answers each with the <c>audg</c> of that volume. A volume waiting to be sent gives way to a
/// newer one, so LMS gets the latest volume without a backlog. Disposing stops the sending once the volume already
/// queued is sent.
/// </summary>
internal sealed partial class LmsPlayerLink : IPlayerLink
{
    #region Fields

    /// <summary>
    /// The volume waiting to be sent
    /// </summary>
    private readonly Channel<int> _volumes = Channel.CreateBounded<int>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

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
    /// Starts sending the volumes of <paramref name="player"/> through <paramref name="rpc"/>
    /// </summary>
    /// <param name="rpc">The JSON-RPC interface of LMS</param>
    /// <param name="player">The player</param>
    /// <param name="closed">Called once when the link is disposed</param>
    /// <param name="logger">The log of the volumes sent</param>
    public LmsPlayerLink(LmsRpcClient rpc, PlayerIdentity player, Action closed, ILogger logger)
    {
        this._closed = closed;
        _ = Task.Run(() => this.SendVolumesAsync(rpc, player, logger));
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public int? Send(int volume)
    {
        this._volumes.Writer.TryWrite(volume);
        return volume;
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
    /// Sends each volume queued to LMS until the link is disposed; a volume not sent is logged and published as
    /// <see cref="Failure"/>, which the next volume sent clears
    /// </summary>
    /// <param name="rpc">The JSON-RPC interface of LMS</param>
    /// <param name="player">The player</param>
    /// <param name="logger">The log of the volumes sent</param>
    private async Task SendVolumesAsync(LmsRpcClient rpc, PlayerIdentity player, ILogger logger)
    {
        string musicServerPlayerId = player.Mac.ToString();
        await foreach (int volume in this._volumes.Reader.ReadAllAsync())
        {
            try
            {
                await rpc.SetVolumeAsync(musicServerPlayerId, volume);
                LogVolumeSent(logger, player.Id, volume);
                if (this.Failure.Current.Value is not null)
                    this.Failure.Publish(null);
            }
            catch (Exception error)
            {
                if (!(error is HttpRequestException || error is IOException || error is TaskCanceledException
                    || error is JsonException || error is ObjectDisposedException))
                    throw;
                LogVolumeNotSent(logger, player.Id, volume, error.Message);
                this.Failure.Publish("lms_volume_not_sent");
            }
        }
    }

    /// <summary>
    /// Logs a volume LMS took
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The player</param>
    /// <param name="volume">The volume, 0 to 100</param>
    [LoggerMessage(Level = LogLevel.Debug, Message = "volume sent to LMS player_id={PlayerId} volume={Volume}")]
    private static partial void LogVolumeSent(ILogger logger, string playerId, int volume);

    /// <summary>
    /// Logs a volume LMS did not take
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="playerId">The player</param>
    /// <param name="volume">The volume, 0 to 100</param>
    /// <param name="error">Why the request failed</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "volume not sent to LMS player_id={PlayerId} volume={Volume} error={Error}")]
    private static partial void LogVolumeNotSent(ILogger logger, string playerId, int volume, string error);

    #endregion

    #region Properties

    /// <inheritdoc/>
    public Watch<string?> Failure { get; } = new Watch<string?>(null);

    #endregion
}
