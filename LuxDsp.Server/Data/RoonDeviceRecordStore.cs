using Microsoft.Data.Sqlite;
using LuxDsp.Engine;
using LuxDsp.Sources.Roon;

namespace LuxDsp.Server.Data;

/// <summary>
/// The players whose Roon device the control has set up, in the <c>roon_device_set_up</c> column of
/// <c>registered_players</c>
/// </summary>
public sealed class RoonDeviceRecordStore : IRoonDeviceRecords
{
    #region Fields

    /// <summary>
    /// The database that holds the table
    /// </summary>
    private readonly Database _database;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the store
    /// </summary>
    /// <param name="database">The database</param>
    public RoonDeviceRecordStore(Database database)
    {
        this._database = database;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public async Task<IReadOnlySet<string>> SetUpAsync(CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = await this._database.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT player_id FROM registered_players WHERE roon_device_set_up = 1";
        HashSet<string> players = new HashSet<string>(StringComparer.Ordinal);
        await using SqliteDataReader rows = await command.ExecuteReaderAsync(cancellationToken);
        while (await rows.ReadAsync(cancellationToken))
            players.Add(rows.GetString(0));

        return players;
    }

    /// <inheritdoc/>
    public async Task MarkSetUpAsync(string playerId, CancellationToken cancellationToken)
    {
        await using SqliteConnection connection = await this._database.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE registered_players SET roon_device_set_up = 1 WHERE player_id = $player";
        command.Parameters.AddWithValue("$player", playerId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    #endregion
}
