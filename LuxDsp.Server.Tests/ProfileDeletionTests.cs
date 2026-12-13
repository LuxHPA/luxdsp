using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Engine;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Profiles;
using LuxDsp.Server.Data;

namespace LuxDsp.Server.Tests;

/// <summary>
/// A profile is always deleted, also when it is assigned, and its players are left without a profile
/// </summary>
public sealed class ProfileDeletionTests
{
    #region Public methods

    /// <summary>
    /// Deleting an assigned profile clears it from the players that had it, and only from them
    /// </summary>
    [Fact]
    public async Task DeletingAnAssignedProfileClearsItFromItsPlayers()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"luxdsp-profile-delete-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            Database database = new Database(Path.Combine(directory, "luxdsp.sqlite3"));
            await Schema.CreateAsync(database);
            await using (SqliteConnection connection = await database.OpenAsync())
            await using (SqliteCommand insert = connection.CreateCommand())
            {
                insert.CommandText = "INSERT INTO profiles (id, revision, document_json, updated_at) "
                    + "VALUES ('warm', 1, '{}', '2026-01-01T00:00:00Z'), ('flat', 1, '{}', '2026-01-01T00:00:00Z');"
                    + "INSERT INTO registered_players (player_id, mac, display_name, profile_id) VALUES "
                    + "('studio', x'020000000001', 'Studio', 'warm'), ('kitchen', x'020000000002', 'Kitchen', 'warm'), "
                    + "('desk', x'020000000003', 'Desk', 'flat'), ('hall', x'020000000004', 'Hall', NULL)";
                await insert.ExecuteNonQueryAsync();
            }

            SoxEngine sox = await SoxEngine.VerifyAsync(Path.Combine(directory, "missing-sox"), CancellationToken.None);
            ProfileRepository profiles = new ProfileRepository(
                database, new ImpulseLibrary(database, directory, sox, NullLogger.Instance), NullLogger.Instance);

            IReadOnlyList<string> cleared = await profiles.DeleteAsync("warm");

            Assert.Equal(["kitchen", "studio"], cleared.Order(StringComparer.Ordinal));
            await using (SqliteConnection connection = await database.OpenAsync())
            await using (SqliteCommand read = connection.CreateCommand())
            {
                read.CommandText = "SELECT player_id, profile_id FROM registered_players ORDER BY player_id;"
                    + "SELECT COUNT(*) FROM profiles WHERE id = 'warm'";
                await using SqliteDataReader rows = await read.ExecuteReaderAsync();
                List<PlayerProfile> players = [];
                while (await rows.ReadAsync())
                    players.Add(new PlayerProfile(rows.GetString(0), rows.IsDBNull(1) ? null : rows.GetString(1)));
                Assert.Equal(
                    [
                        new PlayerProfile("desk", "flat"),
                        new PlayerProfile("hall", null),
                        new PlayerProfile("kitchen", null),
                        new PlayerProfile("studio", null),
                    ],
                    players);
                await rows.NextResultAsync();
                await rows.ReadAsync();
                Assert.Equal(0L, rows.GetInt64(0));
            }

            EngineError missing = await Assert.ThrowsAsync<EngineError>(() => profiles.DeleteAsync("warm"));
            Assert.Equal("not_found", missing.Code);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }

    #endregion

    #region Nested types

    /// <summary>
    /// The profile a registered player is assigned
    /// </summary>
    /// <param name="PlayerId">The id of the player</param>
    /// <param name="ProfileId">The id of the profile, or <see langword="null"/> for none</param>
    private sealed record PlayerProfile(string PlayerId, string? ProfileId);

    #endregion
}
