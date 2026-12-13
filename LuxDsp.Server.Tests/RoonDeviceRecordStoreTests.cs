using Microsoft.Data.Sqlite;
using LuxDsp.Engine;
using LuxDsp.Server.Data;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The players whose Roon device is set up, kept on their row across restarts
/// </summary>
public sealed class RoonDeviceRecordStoreTests
{
    #region Public methods

    /// <summary>
    /// A player registered starts not set up; a player marked stays set up when the database is opened again
    /// </summary>
    [Fact]
    public async Task MarkedPlayerStaysSetUpAcrossOpenings()
    {
        string path = Path.Combine(Path.GetTempPath(), $"luxdsp-roon-devices-{Guid.NewGuid():N}.sqlite3");
        try
        {
            Database database = new Database(path);
            await Schema.CreateAsync(database);
            await using (SqliteConnection connection = await database.OpenAsync())
            await using (SqliteCommand insert = connection.CreateCommand())
            {
                insert.CommandText = "INSERT INTO registered_players (player_id, mac, display_name) "
                    + "VALUES ('studio', x'020000000001', 'Studio'), ('kitchen', x'020000000002', 'Kitchen')";
                await insert.ExecuteNonQueryAsync();
            }

            RoonDeviceRecordStore store = new RoonDeviceRecordStore(database);
            Assert.Empty(await store.SetUpAsync(CancellationToken.None));
            await store.MarkSetUpAsync("studio", CancellationToken.None);
            await store.MarkSetUpAsync("studio", CancellationToken.None);

            Database reopened = new Database(path);
            await Schema.CreateAsync(reopened);
            Assert.Equal(["studio"], await new RoonDeviceRecordStore(reopened).SetUpAsync(CancellationToken.None));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    #endregion
}
