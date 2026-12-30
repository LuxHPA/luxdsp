// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Transports.Raat;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// What LuxDSP keeps as a RAAT endpoint: its identity, in the <c>server_key</c> column of <c>runtime_settings</c>, and
/// the devices of the players, in the <c>raat_devices</c> table; a row goes with its player
/// </summary>
public sealed class RaatDeviceStore : SqliteStore, IRaatDeviceRecords
{
    #region Constructor

    /// <summary>
    /// Creates the store
    /// </summary>
    /// <param name="database">The database</param>
    public RaatDeviceStore(SqliteDatabase database)
        : base(database)
    {
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The identity of this installation, given once with the row of the instance
    /// </summary>
    /// <param name="cancellationToken">Cancels the read</param>
    /// <returns>The identity</returns>
    public async Task<Guid> ReadServerIdAsync(CancellationToken cancellationToken) =>
        Guid.ParseExact((string)(await this.ScalarAsync("SELECT server_key FROM runtime_settings", cancellationToken))!, "N");

    /// <inheritdoc/>
    public async Task<RaatDeviceRecord?> ReadAsync(string playerId, CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand command = Command(
            connection,
            null,
            @"SELECT d.volume, d.muted, d.configuration
            FROM raat_devices AS d JOIN registered_players AS p ON p.id = d.player_id
            WHERE p.player_key = $player",
            new CommandParameter("$player", playerId));
        await using SqliteDataReader row = await command.ExecuteReaderAsync(cancellationToken);
        if (!await row.ReadAsync(cancellationToken))
            return null;

        return new RaatDeviceRecord(row.GetInt32(0), row.GetBoolean(1), row.IsDBNull(2) ? null : row.GetString(2));
    }

    /// <inheritdoc/>
    public async Task SaveAsync(string playerId, RaatDeviceRecord device) =>
        await this.ExecuteAsync(
            @"INSERT INTO raat_devices (player_id, volume, muted, configuration)
            SELECT id, $volume, $muted, $configuration FROM registered_players WHERE player_key = $player
            ON CONFLICT (player_id) DO UPDATE SET volume = excluded.volume, muted = excluded.muted, configuration = excluded.configuration",
            CancellationToken.None,
            new CommandParameter("$player", playerId),
            new CommandParameter("$volume", device.Volume),
            new CommandParameter("$muted", device.Muted),
            new CommandParameter("$configuration", device.Configuration));

    #endregion
}
