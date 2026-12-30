// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Engine;
using LuxDsp.Engine.Players;
using LuxDsp.Server.Data;
using LuxDsp.Transports.Raat;
using LuxDsp.Transports.SlimProto;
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
            "DROP TABLE profile_firfit_elements",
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
    /// An equalizer curve stored before the taps had a column comes back with the 2047 it was designed with
    /// </summary>
    [Fact]
    public async Task TheCurvesStoredBeforeKeepTheirTaps()
    {
        string path = Path.Combine(this._directory, "luxdsp.sqlite3");
        SqliteDatabase before = new SqliteDatabase(path);
        await new EngineSchema().ApplyAsync(before);
        await ExecuteAsync(
            before,
            "DROP TABLE profile_firfit_elements",
            "INSERT INTO profiles (profile_key, revision, name, auto_headroom, headroom_db, updated_at) VALUES ('p', 1, 'P', 1, 0, 0)",
            @"INSERT INTO profile_elements (profile_id, position, element_key, name, bypass, element_type_id)
            SELECT p.id, t.id, t.name, t.name, 0, t.id FROM profiles AS p, element_types AS t WHERE t.name IN ('firfit', 'gain')",
            "UPDATE schema_versions SET version = 2 WHERE name = 'engine'");

        SqliteDatabase after = new SqliteDatabase(path);
        await new EngineSchema().ApplyAsync(after);

        Assert.Equal(1, await ScalarAsync(after, "SELECT COUNT(*) FROM profile_firfit_elements"));
        Assert.Equal(2047, await ScalarAsync(after, "SELECT taps FROM profile_firfit_elements JOIN profile_elements AS e ON e.id = element_id WHERE e.element_key = 'firfit'"));
    }

    /// <summary>
    /// The second step of the server schema leaves the source stored before on its transport and the devices set up
    /// before as Squeezebox devices, and gives the installation an identity that stays
    /// </summary>
    [Fact]
    public async Task TheRaatTransportKeepsWhatWasStored()
    {
        string path = Path.Combine(this._directory, "luxdsp.sqlite3");
        SqliteDatabase before = new SqliteDatabase(path);
        await new EngineSchema().ApplyAsync(before);
        await new ServerSchema().ApplyAsync(before);
        await new PlayerStore(before).RegisterAsync("player-a", null, false, Mac("player-a"), CancellationToken.None);
        await ExecuteAsync(
            before,
            "UPDATE runtime_settings SET transport_kind_id = (SELECT id FROM transport_kinds WHERE name = 'slimproto'), slimproto_port = 3483",
            "DROP TABLE raat_devices",
            "DROP TABLE roon_devices_set_up",
            "CREATE TABLE roon_devices_set_up (id INTEGER PRIMARY KEY AUTOINCREMENT, player_id INTEGER NOT NULL UNIQUE REFERENCES registered_players(id) ON DELETE CASCADE) STRICT",
            "INSERT INTO roon_devices_set_up (player_id) SELECT id FROM registered_players",
            "ALTER TABLE runtime_settings DROP COLUMN server_key",
            "DELETE FROM transport_kinds WHERE name = 'raat'",
            "UPDATE schema_versions SET version = 1 WHERE name = 'server'");

        SqliteDatabase after = new SqliteDatabase(path);
        await new EngineSchema().ApplyAsync(after);
        await new ServerSchema().ApplyAsync(after);

        Assert.Equal(1, await ScalarAsync(
            after,
            "SELECT COUNT(*) FROM runtime_settings JOIN transport_kinds ON transport_kinds.id = transport_kind_id WHERE name = 'slimproto' AND slimproto_port = 3483"));
        RoonDeviceRecordStore devices = new RoonDeviceRecordStore(after);
        Assert.Equal(["player-a"], await devices.SetUpAsync(SlimProtoTransport.Kind, CancellationToken.None));
        Assert.Empty(await devices.SetUpAsync(RaatTransport.Kind, CancellationToken.None));
        await devices.MarkSetUpAsync("player-a", RaatTransport.Kind, CancellationToken.None);
        Assert.Equal(["player-a"], await devices.SetUpAsync(RaatTransport.Kind, CancellationToken.None));

        RaatDeviceStore raat = new RaatDeviceStore(after);
        Guid server = await raat.ReadServerIdAsync(CancellationToken.None);
        await new ServerSchema().ApplyAsync(after);
        Assert.NotEqual(Guid.Empty, server);
        Assert.Equal(server, await raat.ReadServerIdAsync(CancellationToken.None));
    }

    /// <summary>
    /// The device of a player comes back as it was last stored, and a player that is gone stores nothing
    /// </summary>
    [Fact]
    public async Task TheRaatDeviceComesBackAsStored()
    {
        SqliteDatabase database = new SqliteDatabase(Path.Combine(this._directory, "luxdsp.sqlite3"));
        await new EngineSchema().ApplyAsync(database);
        await new ServerSchema().ApplyAsync(database);
        await new PlayerStore(database).RegisterAsync("player-a", null, false, Mac("player-a"), CancellationToken.None);
        RaatDeviceStore store = new RaatDeviceStore(database);
        RaatDeviceRecord last = new RaatDeviceRecord(12, true, "{\"volume\":{}}");

        Assert.Null(await store.ReadAsync("player-a", CancellationToken.None));
        await store.SaveAsync("player-a", new RaatDeviceRecord(7, false, null));
        Assert.Equal(new RaatDeviceRecord(7, false, null), await store.ReadAsync("player-a", CancellationToken.None));
        await store.SaveAsync("player-a", last);
        await store.SaveAsync("player-b", last);
        Assert.Equal(last, await store.ReadAsync("player-a", CancellationToken.None));
        Assert.Equal(1, await ScalarAsync(database, "SELECT COUNT(*) FROM raat_devices"));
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
