// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Sources;
using LuxDsp.Sources.Roon;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The players whose Roon device the control has set up on each transport, in the <c>roon_devices_set_up</c> table; a
/// row goes with its player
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
    public async Task<IReadOnlySet<string>> SetUpAsync(TransportKind transport, CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand command = Command(
            connection,
            null,
            "SELECT p.player_key FROM roon_devices_set_up AS r JOIN registered_players AS p ON p.id = r.player_id WHERE r.transport_kind_id = $transport",
            new CommandParameter("$transport", this.Domains.Id(ServerSchema.TransportKinds, transport.Kind)));
        HashSet<string> players = new HashSet<string>(StringComparer.Ordinal);
        await using SqliteDataReader rows = await command.ExecuteReaderAsync(cancellationToken);
        while (await rows.ReadAsync(cancellationToken))
            players.Add(rows.GetString(0));

        return players;
    }

    /// <inheritdoc/>
    public async Task MarkSetUpAsync(string playerId, TransportKind transport, CancellationToken cancellationToken) =>
        await this.ExecuteAsync(
            "INSERT OR IGNORE INTO roon_devices_set_up (player_id, transport_kind_id) SELECT id, $transport FROM registered_players WHERE player_key = $player",
            cancellationToken,
            new CommandParameter("$player", playerId),
            new CommandParameter("$transport", this.Domains.Id(ServerSchema.TransportKinds, transport.Kind)));

    #endregion
}
