// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Engine;
using LuxDsp.Engine.Players;
using LuxDsp.Server.Data;
using LuxHPA.Common.Database;
using LuxHPA.Protocol.Identity;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The steps of the schemas applied to a database that already holds data
/// </summary>
public sealed class SchemaStepTests : IDisposable
{
    #region Fields

    /// <summary>
    /// The directory of the database
    /// </summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"luxdsp-schema-{Guid.NewGuid():N}");

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the directory of the database
    /// </summary>
    public SchemaStepTests()
    {
        Directory.CreateDirectory(this._directory);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The rebuild of the players keeps the counter of their ids: after deleted players the next one takes a new id
    /// </summary>
    [Fact]
    public async Task TheRebuildOfThePlayersKeepsTheirCounter()
    {
        string path = Path.Combine(this._directory, "luxdsp.sqlite3");
        SqliteDatabase before = new SqliteDatabase(path);
        await new EngineSchema().ApplyAsync(before);
        PlayerStore store = new PlayerStore(before);
        foreach (string player in new[] { "player-a", "player-b", "player-c" })
            await store.RegisterAsync(player, null, false, Mac(player), CancellationToken.None);
        await ExecuteAsync(before, "DELETE FROM registered_players WHERE player_key IN ('player-b', 'player-c')");
        // Back to the first step: the rebuild copies the players from the columns the first step gave them
        await ExecuteAsync(
            before,
            "DROP TABLE player_output_rates",
            "DROP TABLE output_backends",
            "DROP TABLE volume_controls",
            "DROP TABLE dsd_choices",
            "DROP TABLE device_samples",
            "DROP TABLE buffer_units",
            "DROP TABLE period_units",
            "DROP TABLE output_ios",
            "UPDATE schema_versions SET version = 1 WHERE name = 'engine'");

        SqliteDatabase after = new SqliteDatabase(path);
        await new EngineSchema().ApplyAsync(after);
        Assert.Equal(3, await ScalarAsync(after, "SELECT seq FROM sqlite_sequence WHERE name = 'registered_players'"));
        await new PlayerStore(after).RegisterAsync("player-d", null, false, Mac("player-d"), CancellationToken.None);

        Assert.Equal(4, await ScalarAsync(after, "SELECT id FROM registered_players WHERE player_key = 'player-d'"));
    }

    /// <summary>
    /// The transport added by the second step of the server schema leaves the source stored before on its transport
    /// </summary>
    [Fact]
    public async Task TheNewTransportKeepsTheStoredOne()
    {
        string path = Path.Combine(this._directory, "luxdsp.sqlite3");
        SqliteDatabase before = new SqliteDatabase(path);
        await new EngineSchema().ApplyAsync(before);
        await new ServerSchema().ApplyAsync(before);
        await ExecuteAsync(
            before,
            "UPDATE runtime_settings SET transport_kind_id = (SELECT id FROM transport_kinds WHERE name = 'slimproto'), slimproto_port = 3483",
            "DELETE FROM transport_kinds WHERE name = 'raat'",
            "UPDATE schema_versions SET version = 1 WHERE name = 'server'");

        SqliteDatabase after = new SqliteDatabase(path);
        await new EngineSchema().ApplyAsync(after);
        await new ServerSchema().ApplyAsync(after);

        Assert.Equal(1, await ScalarAsync(after, "SELECT COUNT(*) FROM transport_kinds WHERE name = 'raat'"));
        Assert.Equal(1, await ScalarAsync(
            after,
            "SELECT COUNT(*) FROM runtime_settings JOIN transport_kinds ON transport_kinds.id = transport_kind_id WHERE name = 'slimproto' AND slimproto_port = 3483"));
    }

    /// <summary>
    /// Deletes the directory of the database
    /// </summary>
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(this._directory, true);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The MAC derived from <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The player id</param>
    /// <returns>The MAC of the player</returns>
    private static byte[] Mac(string playerId)
    {
        byte[] mac = new byte[6];
        Assert.Null(PlayerId.DerivePlayerMac(playerId, mac));
        return mac;
    }

    /// <summary>
    /// Runs <paramref name="statements"/> on <paramref name="database"/>
    /// </summary>
    /// <param name="database">The database</param>
    /// <param name="statements">The statements, in order</param>
    private static async Task ExecuteAsync(SqliteDatabase database, params string[] statements)
    {
        await using SqliteConnection connection = await database.OpenAsync();
        foreach (string statement in statements)
        {
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>
    /// The integer <paramref name="query"/> reads from <paramref name="database"/>
    /// </summary>
    /// <param name="database">The database</param>
    /// <param name="query">The query of one integer</param>
    /// <returns>The integer read</returns>
    private static async Task<long> ScalarAsync(SqliteDatabase database, string query)
    {
        await using SqliteConnection connection = await database.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = query;
        return (long)(await command.ExecuteScalarAsync())!;
    }

    #endregion
}
