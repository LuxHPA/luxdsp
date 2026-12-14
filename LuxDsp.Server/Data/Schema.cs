using Microsoft.Data.Sqlite;
using LuxDsp.Engine;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The SQLite schema: the engine's, then the tables of the server
/// </summary>
public static class Schema
{
    #region Static fields

    /// <summary>
    /// The tables of the server, created when missing
    /// </summary>
    private static readonly string[] s_tables =
    [
        @"CREATE TABLE IF NOT EXISTS runtime_settings (
            id INTEGER PRIMARY KEY NOT NULL CHECK (id = 1),
            revision INTEGER NOT NULL CHECK (revision >= 1),
            payload_json TEXT NOT NULL
        ) STRICT",
        @"CREATE TABLE IF NOT EXISTS setup_state (
            id INTEGER PRIMARY KEY NOT NULL CHECK (id = 1),
            completed_at TEXT NOT NULL
        ) STRICT",
        @"CREATE TABLE IF NOT EXISTS server_log_level (
            id INTEGER PRIMARY KEY NOT NULL CHECK (id = 1),
            level TEXT NOT NULL
        ) STRICT",
        @"CREATE TABLE IF NOT EXISTS lms_radio_sources (
            player_id TEXT PRIMARY KEY NOT NULL,
            provider TEXT NOT NULL
        ) STRICT",
        @"CREATE TABLE IF NOT EXISTS remote_password (
            id INTEGER PRIMARY KEY NOT NULL CHECK (id = 1),
            hash TEXT NOT NULL
        ) STRICT",
        @"CREATE TABLE IF NOT EXISTS remote_totp (
            id INTEGER PRIMARY KEY NOT NULL CHECK (id = 1),
            secret BLOB NOT NULL CHECK (length(secret) = 20),
            last_step INTEGER NOT NULL
        ) STRICT",
        @"CREATE TABLE IF NOT EXISTS remote_devices (
            family_id TEXT PRIMARY KEY NOT NULL,
            device_name TEXT NOT NULL,
            created_at INTEGER NOT NULL,
            last_used_at INTEGER NOT NULL,
            last_ip TEXT,
            current_hash TEXT NOT NULL,
            previous_hash TEXT,
            previous_valid_until INTEGER,
            revoked_at INTEGER,
            CHECK ((previous_hash IS NULL) = (previous_valid_until IS NULL))
        ) STRICT",
        @"CREATE TABLE IF NOT EXISTS remote_failures (
            id INTEGER PRIMARY KEY NOT NULL CHECK (id = 1),
            wrong_passwords INTEGER NOT NULL CHECK (wrong_passwords >= 0),
            wrong_codes INTEGER NOT NULL CHECK (wrong_codes >= 0)
        ) STRICT",
    ];

    #endregion

    #region Public methods

    /// <summary>
    /// Applies the engine's schema and creates the tables of the server that are missing
    /// </summary>
    /// <param name="database">The database to create the tables in</param>
    public static async Task CreateAsync(SqliteDatabase database)
    {
        await new EngineSchema().ApplyAsync(database);
        await using SqliteConnection connection = await database.OpenAsync();
        foreach (string table in s_tables)
        {
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = table;
            await command.ExecuteNonQueryAsync();
        }
    }

    #endregion
}
