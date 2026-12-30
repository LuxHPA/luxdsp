// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxHPA.RoonBroker.Raat;
using System.Data.Common;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace LuxDsp.Transports.Raat;

/// <summary>
/// What the device of a player keeps from one session to the next. Each change is stored in the background; one waiting
/// to be stored gives way to a newer one. Disposing completes once the last change is stored.
/// </summary>
internal sealed partial class RaatDeviceState : IAsyncDisposable
{
    #region Fields

    /// <summary>
    /// The changes to store
    /// </summary>
    private readonly Channel<RaatDeviceRecord> _changes = Channel.CreateBounded<RaatDeviceRecord>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    /// <summary>
    /// The storing of the changes
    /// </summary>
    private readonly Task _saving;

    /// <summary>
    /// Serializes the changes
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The device
    /// </summary>
    private volatile RaatDeviceRecord _record;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the state of the device of a player
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="stored">The stored device; <see langword="null"/> for a new one, at volume 0</param>
    /// <param name="devices">Where the device is stored</param>
    /// <param name="logger">The log of the changes not stored</param>
    public RaatDeviceState(string playerId, RaatDeviceRecord? stored, IRaatDeviceRecords devices, ILogger logger)
    {
        this._record = stored ?? new RaatDeviceRecord(0, false, null);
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
    /// Changes the device, and stores it when it differs
    /// </summary>
    /// <param name="change">The change</param>
    private void Change(Func<RaatDeviceRecord, RaatDeviceRecord> change)
    {
        lock (this._gate)
        {
            RaatDeviceRecord changed = change(this._record);
            if (changed == this._record)
                return;

            this._record = changed;
            this._changes.Writer.TryWrite(changed);
        }
    }

    /// <summary>
    /// Stores the changes until the state is disposed
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="devices">Where the device is stored</param>
    /// <param name="logger">The log of the changes not stored</param>
    /// <returns>A task that completes once the last change is stored</returns>
    private async Task SaveChangesAsync(string playerId, IRaatDeviceRecords devices, ILogger logger)
    {
        await foreach (RaatDeviceRecord changed in this._changes.Reader.ReadAllAsync())
        {
            try
            {
                await devices.SaveAsync(playerId, changed);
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
    /// The volume the Core set, 0 until it sets one
    /// </summary>
    public RaatVolume Volume
    {
        get
        {
            RaatDeviceRecord record = this._record;
            return new RaatVolume(record.Volume, record.Muted);
        }
        set => this.Change(record => record with { Volume = value.Value, Muted = value.IsMuted });
    }

    /// <summary>
    /// The configuration of the device the Core stored
    /// </summary>
    public JsonObject? Configuration
    {
        get => this._record.Configuration is string configuration ? JsonNode.Parse(configuration)!.AsObject() : null;
        set => this.Change(record => record with { Configuration = value?.ToJsonString() });
    }

    #endregion
}
