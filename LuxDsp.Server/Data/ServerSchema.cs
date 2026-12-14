using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The schema of the server's tables: the row of the instance in <c>runtime_settings</c>, the radio sources of the LMS
/// players, the players whose Roon device is set up and the devices of the remote access
/// </summary>
public sealed class ServerSchema : DatabaseSchema
{
    #region Properties

    /// <inheritdoc/>
    protected override string Name => "server";

    /// <inheritdoc/>
    protected override IReadOnlyList<SchemaStep> Steps { get; } =
    [
        new SchemaStep(
        [
            @"CREATE TABLE IF NOT EXISTS runtime_settings (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                revision INTEGER NOT NULL,
                payload_json TEXT,
                log_level TEXT,
                setup_completed_at INTEGER,
                remote_password_hash TEXT,
                totp_secret BLOB,
                totp_last_step INTEGER,
                wrong_passwords INTEGER NOT NULL,
                wrong_codes INTEGER NOT NULL
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS lms_radio_sources (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                lms_player_key TEXT NOT NULL UNIQUE,
                provider TEXT NOT NULL
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS roon_devices_set_up (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                player_id INTEGER NOT NULL UNIQUE REFERENCES registered_players(id) ON DELETE CASCADE
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS remote_devices (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                family_key TEXT NOT NULL UNIQUE,
                device_name TEXT NOT NULL,
                created_at INTEGER NOT NULL,
                last_used_at INTEGER NOT NULL,
                last_ip TEXT,
                current_hash TEXT NOT NULL,
                previous_hash TEXT,
                previous_valid_until INTEGER,
                revoked_at INTEGER
            ) STRICT",
        ]),
    ];

    /// <inheritdoc/>
    protected override IReadOnlyList<DomainTable> Domains { get; } = [];

    /// <summary>
    /// The row of the instance, at revision 1 and without failures, which every store of the server then reads and
    /// updates
    /// </summary>
    protected override IReadOnlyList<string> InitialRows { get; } =
    [
        @"INSERT INTO runtime_settings (revision, wrong_passwords, wrong_codes)
            SELECT 1, 0, 0 WHERE NOT EXISTS (SELECT 1 FROM runtime_settings)",
    ];

    #endregion
}
