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
    #region Static fields

    /// <summary>
    /// Takes away what the steps of the server schema after the second add
    /// </summary>
    private static readonly string[] s_undoMusicServers =
    [
        "ALTER TABLE runtime_settings DROP COLUMN proposed_source_kind_id",
        "ALTER TABLE runtime_settings DROP COLUMN proposed_source_address",
        "DROP TABLE source_libraries",
        "DROP TABLE opensubsonic_sources",
        "DROP TABLE jellyfin_sources",
        "DROP TABLE plex_sources",
        "DROP TABLE plex_addresses",
        "DELETE FROM source_kinds WHERE name IN ('opensubsonic', 'jellyfin', 'plex')",
    ];

    #endregion

    #region Fields

    /// <summary>
    /// The database of the test
    /// </summary>
    private readonly TemporaryDatabase _database = new TemporaryDatabase();

    #endregion

    #region Public methods

    /// <summary>
    /// The rebuild of the players keeps the counter of their ids: after deleted players the next one takes a new id
    /// </summary>
    [Fact]
    public async Task TheRebuildOfThePlayersKeepsTheirCounter()
    {
        string path = this._database.File;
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
        string path = this._database.File;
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
        SqliteDatabase before = await this._database.OpenAsync();
        await new PlayerStore(before).RegisterAsync("player-a", null, false, Mac("player-a"), CancellationToken.None);
        await ExecuteAsync(before, s_undoMusicServers);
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

        SqliteDatabase after = await this._database.OpenAsync();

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
    /// The steps that add the OpenSubsonic, the Jellyfin and the Plex source leave the source stored before as it was
    /// </summary>
    [Fact]
    public async Task TheNewSourcesKeepTheOneStored()
    {
        SqliteDatabase before = await this._database.OpenAsync();
        await ExecuteAsync(before, s_undoMusicServers);
        await ExecuteAsync(
            before,
            "UPDATE runtime_settings SET source_kind_id = (SELECT id FROM source_kinds WHERE name = 'lms')",
            "INSERT INTO lms_sources (settings_id, host) SELECT id, 'lms.example' FROM runtime_settings",
            "UPDATE schema_versions SET version = 2 WHERE name = 'server'");

        SqliteDatabase after = await this._database.OpenAsync();

        Assert.Equal(1, await ScalarAsync(
            after,
            @"SELECT COUNT(*) FROM runtime_settings AS r JOIN source_kinds AS k ON k.id = r.source_kind_id
            JOIN lms_sources AS l ON l.settings_id = r.id WHERE k.name = 'lms' AND l.host = 'lms.example'"));
        Assert.Equal(3, await ScalarAsync(
            after, "SELECT COUNT(*) FROM source_kinds WHERE name IN ('opensubsonic', 'jellyfin', 'plex')"));
    }

    /// <summary>
    /// The configuration of a RAAT device comes back as it was last stored, and a player that is gone stores nothing
    /// </summary>
    [Fact]
    public async Task TheRaatConfigurationComesBackAsStored()
    {
        SqliteDatabase database = await this._database.OpenAsync();
        await new PlayerStore(database).RegisterAsync("player-a", null, false, Mac("player-a"), CancellationToken.None);
        RaatDeviceStore store = new RaatDeviceStore(database);
        const string Last = "{\"volume\":{}}";

        Assert.Null(await store.ReadConfigurationAsync("player-a", CancellationToken.None));
        await store.SaveConfigurationAsync("player-a", "{}");
        await store.SaveConfigurationAsync("player-a", Last);
        await store.SaveConfigurationAsync("player-b", Last);
        Assert.Equal(Last, await store.ReadConfigurationAsync("player-a", CancellationToken.None));
        Assert.Equal(1, await ScalarAsync(database, "SELECT COUNT(*) FROM raat_devices"));
    }

    /// <summary>
    /// Deletes the database
    /// </summary>
    public void Dispose()
    {
        this._database.Dispose();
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
