using LuxHPA.Common.Database;

namespace LuxDsp.Engine;

/// <summary>
/// The schema of the engine's tables: profiles, FIR impulses with their variants, and registered players
/// </summary>
public sealed class EngineSchema : DatabaseSchema
{
    #region Properties

    /// <inheritdoc/>
    protected override string Name => "engine";

    /// <inheritdoc/>
    protected override IReadOnlyList<SchemaStep> Steps { get; } =
    [
        new SchemaStep(
        [
            @"CREATE TABLE IF NOT EXISTS profiles (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                profile_key TEXT NOT NULL UNIQUE,
                revision INTEGER NOT NULL,
                document_json TEXT NOT NULL,
                updated_at INTEGER NOT NULL
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS fir_impulses (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                impulse_key TEXT NOT NULL UNIQUE,
                name TEXT NOT NULL,
                channels INTEGER NOT NULL,
                channel_map_json TEXT NOT NULL,
                created_at INTEGER NOT NULL DEFAULT (unixepoch())
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS fir_variants (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                impulse_id INTEGER NOT NULL REFERENCES fir_impulses(id) ON DELETE CASCADE,
                sample_rate_hz INTEGER NOT NULL,
                file_stem TEXT NOT NULL UNIQUE,
                taps INTEGER NOT NULL,
                sha256 TEXT NOT NULL,
                filename TEXT,
                generated_from_hz INTEGER,
                peak_offset_samples INTEGER NOT NULL,
                peak_offset_seconds REAL NOT NULL,
                created_at INTEGER NOT NULL DEFAULT (unixepoch()),
                UNIQUE (impulse_id, sample_rate_hz)
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS profile_impulse_refs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                profile_id INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
                impulse_id INTEGER NOT NULL REFERENCES fir_impulses(id) ON DELETE RESTRICT,
                UNIQUE (profile_id, impulse_id)
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS registered_players (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                player_key TEXT NOT NULL UNIQUE,
                mac BLOB NOT NULL UNIQUE,
                display_name TEXT NOT NULL,
                profile_id INTEGER REFERENCES profiles(id),
                conversion_json TEXT NOT NULL
                    DEFAULT '{""bit_perfect"":false,""mode"":{""kind"":""automatic""}}',
                pending_volume_left INTEGER,
                pending_volume_right INTEGER,
                roon_device_set_up INTEGER NOT NULL DEFAULT 0
            ) STRICT",
        ]),
    ];

    /// <inheritdoc/>
    protected override IReadOnlyList<DomainTable> Domains { get; } = [];

    #endregion
}
