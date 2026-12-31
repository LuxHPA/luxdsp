// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using LuxDsp.Server.Settings;
using LuxDsp.Sources.Jellyfin;
using LuxDsp.Sources.Lms;
using LuxDsp.Sources.OpenSubsonic;
using LuxDsp.Sources.Plex;
using LuxDsp.Sources.Roon;
using LuxDsp.Transports.Raat;
using LuxDsp.Transports.SlimProto;
using LuxHPA.Common.Database;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Data;

/// <summary>
/// The schema of the server's tables: the row of the instance in <c>runtime_settings</c> with the tables of its source,
/// the radio sources of the LMS players, the players whose Roon device is set up, the RAAT devices of the players, the
/// devices of the remote access and the sessions of the web interface
/// </summary>
public sealed class ServerSchema : DatabaseSchema
{
    #region Constants

    /// <summary>
    /// The domain table of the backends of the engine
    /// </summary>
    public const string EngineBackends = "engine_backends";

    /// <summary>
    /// The domain table of <see cref="VulkanProfile"/>
    /// </summary>
    public const string VulkanProfiles = "vulkan_profiles";

    /// <summary>
    /// The domain table of the kinds of source
    /// </summary>
    public const string SourceKinds = "source_kinds";

    /// <summary>
    /// The domain table of the kinds of stream transport
    /// </summary>
    public const string TransportKinds = "transport_kinds";

    /// <summary>
    /// The domain table of <see cref="M.ServerLogLevel"/>
    /// </summary>
    public const string LogLevels = "log_levels";

    /// <summary>
    /// The domain table of <see cref="SessionKind"/>
    /// </summary>
    public const string SessionKinds = "session_kinds";

    /// <summary>
    /// The backend of <see cref="CpuBackend"/>
    /// </summary>
    public const string BackendCpu = "cpu";

    /// <summary>
    /// The backend of <see cref="CpuReferenceBackend"/>
    /// </summary>
    public const string BackendCpuReference = "cpu_reference";

    /// <summary>
    /// The backend of <see cref="VulkanBackend"/>
    /// </summary>
    public const string BackendVulkan = "vulkan";

    #endregion

    #region Properties

    /// <inheritdoc/>
    protected override string Name => "server";

    /// <inheritdoc/>
    protected override IReadOnlyList<SchemaStep> Steps { get; } =
    [
        new SchemaStep(
        [
            @"CREATE TABLE IF NOT EXISTS engine_backends (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO engine_backends (name) VALUES ('cpu'), ('cpu_reference'), ('vulkan')",
            @"CREATE TABLE IF NOT EXISTS vulkan_profiles (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO vulkan_profiles (name) VALUES ('fast'), ('precise'), ('reference')",
            @"CREATE TABLE IF NOT EXISTS source_kinds (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO source_kinds (name) VALUES ('lms'), ('roon')",
            @"CREATE TABLE IF NOT EXISTS transport_kinds (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO transport_kinds (name) VALUES ('slimproto')",
            @"CREATE TABLE IF NOT EXISTS log_levels (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO log_levels (name) VALUES ('error'), ('warn'), ('info'), ('debug')",
            @"CREATE TABLE IF NOT EXISTS runtime_settings (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                revision INTEGER NOT NULL,
                max_pipelines INTEGER NOT NULL,
                multi_threaded INTEGER NOT NULL,
                buffer_samples INTEGER,
                engine_backend_id INTEGER NOT NULL REFERENCES engine_backends(id),
                vulkan_profile_id INTEGER REFERENCES vulkan_profiles(id),
                source_kind_id INTEGER REFERENCES source_kinds(id),
                transport_kind_id INTEGER REFERENCES transport_kinds(id),
                slimproto_port INTEGER,
                log_level_id INTEGER REFERENCES log_levels(id),
                setup_completed_at INTEGER,
                remote_password_hash TEXT,
                totp_secret BLOB,
                totp_last_step INTEGER,
                wrong_passwords INTEGER NOT NULL,
                wrong_codes INTEGER NOT NULL
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS lms_sources (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                settings_id INTEGER NOT NULL UNIQUE REFERENCES runtime_settings(id) ON DELETE CASCADE,
                host TEXT NOT NULL,
                control_port INTEGER,
                username TEXT,
                password TEXT
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS roon_sources (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                settings_id INTEGER NOT NULL UNIQUE REFERENCES runtime_settings(id) ON DELETE CASCADE,
                host TEXT NOT NULL,
                roon_profile_key TEXT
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
            @"CREATE TABLE IF NOT EXISTS session_kinds (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO session_kinds (name) VALUES ('local'), ('remote')",
            @"CREATE TABLE IF NOT EXISTS admin_sessions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                token_hash TEXT NOT NULL UNIQUE,
                csrf_token TEXT NOT NULL,
                expires_at INTEGER NOT NULL,
                session_kind_id INTEGER NOT NULL REFERENCES session_kinds(id),
                remote_device_id INTEGER REFERENCES remote_devices(id) ON DELETE CASCADE
            ) STRICT",
        ]),
        new SchemaStep(
        [
            "INSERT INTO transport_kinds (name) VALUES ('raat')",
            "ALTER TABLE runtime_settings ADD COLUMN server_key TEXT",
            @"CREATE TABLE IF NOT EXISTS raat_devices (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                player_id INTEGER NOT NULL UNIQUE REFERENCES registered_players(id) ON DELETE CASCADE,
                configuration TEXT
            ) STRICT",
            // A Roon device is set up once on each transport: the ones already set up are Squeezebox devices
            @"CREATE TABLE roon_devices_set_up_rebuilt (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                player_id INTEGER NOT NULL REFERENCES registered_players(id) ON DELETE CASCADE,
                transport_kind_id INTEGER NOT NULL REFERENCES transport_kinds(id),
                UNIQUE (player_id, transport_kind_id)
            ) STRICT",
            @"INSERT INTO roon_devices_set_up_rebuilt (id, player_id, transport_kind_id)
                SELECT id, player_id, (SELECT id FROM transport_kinds WHERE name = 'slimproto') FROM roon_devices_set_up",
            "DROP TABLE roon_devices_set_up",
            "ALTER TABLE roon_devices_set_up_rebuilt RENAME TO roon_devices_set_up",
        ]),
        new SchemaStep(
        [
            "INSERT INTO source_kinds (name) VALUES ('opensubsonic')",
            @"CREATE TABLE IF NOT EXISTS opensubsonic_sources (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                settings_id INTEGER NOT NULL UNIQUE REFERENCES runtime_settings(id) ON DELETE CASCADE,
                address TEXT NOT NULL,
                username TEXT NOT NULL,
                password TEXT NOT NULL,
                accepted_certificate TEXT
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS source_libraries (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                settings_id INTEGER NOT NULL REFERENCES runtime_settings(id) ON DELETE CASCADE,
                library_key TEXT NOT NULL,
                name TEXT NOT NULL,
                UNIQUE (settings_id, library_key)
            ) STRICT",
        ]),
        new SchemaStep(
        [
            "INSERT INTO source_kinds (name) VALUES ('jellyfin')",
            @"CREATE TABLE IF NOT EXISTS jellyfin_sources (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                settings_id INTEGER NOT NULL UNIQUE REFERENCES runtime_settings(id) ON DELETE CASCADE,
                address TEXT NOT NULL,
                accepted_certificate TEXT,
                user_key TEXT NOT NULL,
                username TEXT NOT NULL,
                token TEXT NOT NULL
            ) STRICT",
        ]),
        new SchemaStep(
        [
            "INSERT INTO source_kinds (name) VALUES ('plex')",
            @"CREATE TABLE IF NOT EXISTS plex_sources (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                settings_id INTEGER NOT NULL UNIQUE REFERENCES runtime_settings(id) ON DELETE CASCADE,
                address TEXT NOT NULL,
                accepted_certificate TEXT,
                server_key TEXT NOT NULL,
                account_token TEXT NOT NULL,
                server_token TEXT NOT NULL
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS plex_addresses (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                settings_id INTEGER NOT NULL REFERENCES runtime_settings(id) ON DELETE CASCADE,
                address TEXT NOT NULL,
                UNIQUE (settings_id, address)
            ) STRICT",
        ]),
        new SchemaStep(
        [
            "ALTER TABLE runtime_settings ADD COLUMN proposed_source_kind_id INTEGER REFERENCES source_kinds(id)",
            "ALTER TABLE runtime_settings ADD COLUMN proposed_source_address TEXT",
        ]),
    ];

    /// <inheritdoc/>
    protected override IReadOnlyList<DomainTable> Domains { get; } =
    [
        new DomainTable(EngineBackends, [BackendCpu, BackendCpuReference, BackendVulkan]),
        DomainTable.Of<VulkanProfile>(VulkanProfiles),
        new DomainTable(
            SourceKinds,
            [
                LmsSourceProvider.SourceKind,
                RoonSourceProvider.SourceKind,
                OpenSubsonicSourceProvider.SourceKind,
                JellyfinSourceProvider.SourceKind,
                PlexSourceProvider.SourceKind,
            ]),
        new DomainTable(TransportKinds, [SlimProtoTransport.Kind.Kind, RaatTransport.Kind.Kind]),
        DomainTable.Of<M.ServerLogLevel>(LogLevels),
        DomainTable.Of<SessionKind>(SessionKinds),
    ];

    /// <summary>
    /// The row of the instance, at revision 1, with the engine on one thread of the CPU, no source and no failures,
    /// which every store of the server then reads and updates, and the identity of the installation
    /// </summary>
    protected override IReadOnlyList<string> InitialRows { get; } =
    [
        $@"INSERT INTO runtime_settings (revision, max_pipelines, multi_threaded, engine_backend_id, wrong_passwords, wrong_codes)
            SELECT 1, {SettingsStore.DefaultMaxPipelines}, 0, (SELECT id FROM engine_backends WHERE name = '{BackendCpu}'), 0, 0
            WHERE NOT EXISTS (SELECT 1 FROM runtime_settings)",
        "UPDATE runtime_settings SET server_key = lower(hex(randomblob(16))) WHERE server_key IS NULL",
    ];

    #endregion
}
