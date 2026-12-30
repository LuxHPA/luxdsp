// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxHPA.RoonBroker.Raat;
using System.Data.Common;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace LuxDsp.Transports.Raat;

/// <summary>
/// What the device of a player keeps from one session to the next: its volume in memory, and its configuration also
/// stored. Each change of the configuration is stored in the background; one waiting to be stored gives way to a newer
/// one. Disposing completes once the last change is stored.
/// </summary>
internal sealed partial class RaatDeviceState : IAsyncDisposable
{
    #region Fields

    /// <summary>
    /// The configurations to store
    /// </summary>
    private readonly Channel<string?> _changes = Channel.CreateBounded<string?>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    /// <summary>
    /// The storing of the changes
    /// </summary>
    private readonly Task _saving;

    /// <summary>
    /// The configuration, in JSON
    /// </summary>
    private volatile string? _configuration;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the state of the device of a player
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="stored">The stored configuration; <see langword="null"/> before the Core stores one</param>
    /// <param name="devices">Where the configuration is stored</param>
    /// <param name="logger">The log of the changes not stored</param>
    public RaatDeviceState(string playerId, string? stored, IRaatDeviceRecords devices, ILogger logger)
    {
        this._configuration = stored;
        this._saving = Task.Run(() => this.SaveChangesAsync(playerId, devices, logger));
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        this._changes.Writer.TryComplete();
        await this._saving;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Stores the changes until the state is disposed
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="devices">Where the configuration is stored</param>
    /// <param name="logger">The log of the changes not stored</param>
    /// <returns>A task that completes once the last change is stored</returns>
    private async Task SaveChangesAsync(string playerId, IRaatDeviceRecords devices, ILogger logger)
    {
        await foreach (string? changed in this._changes.Reader.ReadAllAsync())
        {
            try
            {
                await devices.SaveConfigurationAsync(playerId, changed);
            }
            catch (DbException error)
            {
                LogNotStored(logger, playerId, error.Message);
            }
        }
    }

    /// <summary>
    /// A change was not stored: a restart brings back the one before
    /// </summary>
    [LoggerMessage(Level = LogLevel.Warning, Message = "RAAT device not stored player_id={PlayerId} error={Error}")]
    private static partial void LogNotStored(ILogger logger, string playerId, string error);

    #endregion

    #region Properties

    /// <summary>
    /// The volume of the device, 0 until one is set. The session of the device serializes its changes.
    /// </summary>
    public RaatVolume Volume { get; set; } = new RaatVolume(0, false);

    /// <summary>
    /// The configuration of the device the Core stored
    /// </summary>
    public JsonObject? Configuration
    {
        get => this._configuration is string configuration ? JsonNode.Parse(configuration)!.AsObject() : null;
        set
        {
            this._configuration = value?.ToJsonString();
            this._changes.Writer.TryWrite(this._configuration);
        }
    }

    #endregion
}
