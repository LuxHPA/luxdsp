// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Sources.Roon;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The players whose Roon device the control has set up, in the <c>roon_devices_set_up</c> table; a row goes with
/// its player
/// </summary>
public sealed class RoonDeviceRecordStore : SqliteStore, IRoonDeviceRecords
{
    #region Constructor

    /// <summary>
    /// Creates the store
    /// </summary>
    /// <param name="database">The database</param>
    public RoonDeviceRecordStore(SqliteDatabase database)
        : base(database)
    {
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public async Task<IReadOnlySet<string>> SetUpAsync(CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand command = Command(
            connection,
            null,
            "SELECT p.player_key FROM roon_devices_set_up AS r JOIN registered_players AS p ON p.id = r.player_id");
        HashSet<string> players = new HashSet<string>(StringComparer.Ordinal);
        await using SqliteDataReader rows = await command.ExecuteReaderAsync(cancellationToken);
        while (await rows.ReadAsync(cancellationToken))
            players.Add(rows.GetString(0));

        return players;
    }

    /// <inheritdoc/>
    public async Task MarkSetUpAsync(string playerId, CancellationToken cancellationToken) =>
        await this.ExecuteAsync(
            "INSERT OR IGNORE INTO roon_devices_set_up (player_id) SELECT id FROM registered_players WHERE player_key = $player",
            cancellationToken,
            new CommandParameter("$player", playerId));

    #endregion
}
