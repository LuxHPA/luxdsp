using Microsoft.Data.Sqlite;
using LuxDsp.Sources.Roon;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The players whose Roon device the control has set up, in the <c>roon_device_set_up</c> column of
/// <c>registered_players</c>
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
        await using SqliteCommand command = Command(connection, null, "SELECT player_key FROM registered_players WHERE roon_device_set_up = 1");
        HashSet<string> players = new HashSet<string>(StringComparer.Ordinal);
        await using SqliteDataReader rows = await command.ExecuteReaderAsync(cancellationToken);
        while (await rows.ReadAsync(cancellationToken))
            players.Add(rows.GetString(0));

        return players;
    }

    /// <inheritdoc/>
    public async Task MarkSetUpAsync(string playerId, CancellationToken cancellationToken) =>
        await this.ExecuteAsync(
            "UPDATE registered_players SET roon_device_set_up = 1 WHERE player_key = $player",
            cancellationToken,
            new CommandParameter("$player", playerId));

    #endregion
}
