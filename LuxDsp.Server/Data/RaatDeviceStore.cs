// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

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
    public async Task<string?> ReadConfigurationAsync(string playerId, CancellationToken cancellationToken) =>
        await this.ScalarAsync(
            @"SELECT d.configuration
            FROM raat_devices AS d JOIN registered_players AS p ON p.id = d.player_id
            WHERE p.player_key = $player",
            cancellationToken,
            new CommandParameter("$player", playerId)) as string;

    /// <inheritdoc/>
    public async Task SaveConfigurationAsync(string playerId, string? configuration) =>
        await this.ExecuteAsync(
            @"INSERT INTO raat_devices (player_id, configuration)
            SELECT id, $configuration FROM registered_players WHERE player_key = $player
            ON CONFLICT (player_id) DO UPDATE SET configuration = excluded.configuration",
            CancellationToken.None,
            new CommandParameter("$player", playerId),
            new CommandParameter("$configuration", configuration));

    #endregion
}
