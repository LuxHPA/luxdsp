using Microsoft.Data.Sqlite;
using LuxDsp.Engine;

namespace LuxDsp.Server.Data;

/// <summary>
/// The SQLite schema
/// </summary>
public static class Schema
{
    #region Static fields

    /// <summary>
    /// The tables, created when missing
    /// </summary>
    private static readonly string[] s_tables =
    [
        @"CREATE TABLE IF NOT EXISTS profiles (
            id TEXT PRIMARY KEY NOT NULL,
            revision INTEGER NOT NULL CHECK (revision >= 1),
            document_json TEXT NOT NULL,
            updated_at TEXT NOT NULL
        ) STRICT",
        @"CREATE TABLE IF NOT EXISTS fir_impulses (
            id TEXT PRIMARY KEY NOT NULL,
            name TEXT NOT NULL,
            channels INTEGER NOT NULL CHECK (channels >= 1),
            channel_map_json TEXT NOT NULL,
            created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
        ) STRICT",
        @"CREATE TABLE IF NOT EXISTS fir_variants (
            impulse_id TEXT NOT NULL,
            sample_rate_hz INTEGER NOT NULL CHECK (sample_rate_hz BETWEEN 8000 AND 768000),
            file_stem TEXT NOT NULL,
            taps INTEGER NOT NULL CHECK (taps >= 1),
            sha256 TEXT NOT NULL CHECK (length(sha256) = 64),
            filename TEXT,
            generated_from_hz INTEGER,
            peak_offset_samples INTEGER NOT NULL,
            peak_offset_seconds REAL NOT NULL,
            created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
            PRIMARY KEY (impulse_id, sample_rate_hz),
            CHECK ((filename IS NULL) <> (generated_from_hz IS NULL)),
            FOREIGN KEY (impulse_id) REFERENCES fir_impulses(id) ON DELETE CASCADE
        ) STRICT",
        @"CREATE TABLE IF NOT EXISTS profile_impulse_refs (
            profile_id TEXT NOT NULL,
            impulse_id TEXT NOT NULL,
            PRIMARY KEY (profile_id, impulse_id),
            FOREIGN KEY (profile_id) REFERENCES profiles(id) ON DELETE CASCADE,
            FOREIGN KEY (impulse_id) REFERENCES fir_impulses(id) ON DELETE RESTRICT
        ) STRICT",
        @"CREATE TABLE IF NOT EXISTS runtime_settings (
            id INTEGER PRIMARY KEY NOT NULL CHECK (id = 1),
            revision INTEGER NOT NULL CHECK (revision >= 1),
            payload_json TEXT NOT NULL
        ) STRICT",
        @"CREATE TABLE IF NOT EXISTS registered_players (
            player_id TEXT PRIMARY KEY NOT NULL,
            mac BLOB NOT NULL UNIQUE CHECK (length(mac) = 6),
            display_name TEXT NOT NULL,
            profile_id TEXT,
            conversion_json TEXT NOT NULL
                DEFAULT '{""bit_perfect"":false,""mode"":{""kind"":""automatic""}}',
            pending_volume_left INTEGER CHECK (pending_volume_left BETWEEN 0 AND 65536),
            pending_volume_right INTEGER CHECK (pending_volume_right BETWEEN 0 AND 65536),
            roon_device_set_up INTEGER NOT NULL DEFAULT 0 CHECK (roon_device_set_up IN (0, 1)),
            CHECK ((pending_volume_left IS NULL) = (pending_volume_right IS NULL))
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
    /// Creates the tables that are missing
    /// </summary>
    /// <param name="database">The database to create the tables in</param>
    public static async Task CreateAsync(Database database)
    {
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
