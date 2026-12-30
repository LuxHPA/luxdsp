// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Profiles;
using LuxHPA.Common.Database;

namespace LuxDsp.Engine;

/// <summary>
/// The schema of the engine's tables: registered players with their conversions, FIR impulses with their channels and
/// variants, and profiles with their elements
/// </summary>
public sealed class EngineSchema : DatabaseSchema
{
    #region Constants

    /// <summary>
    /// The domain table of the modes of <see cref="Conversion.Mode"/>
    /// </summary>
    public const string ConversionModes = "conversion_modes";

    /// <summary>
    /// The domain table of the formats of a source and of an output
    /// </summary>
    public const string AudioFormats = "audio_formats";

    /// <summary>
    /// The domain table of <see cref="Conversion.Quality"/>
    /// </summary>
    public const string ResamplerQualities = "resampler_qualities";

    /// <summary>
    /// The domain table of <see cref="Conversion.Phase"/>
    /// </summary>
    public const string ResamplerPhases = "resampler_phases";

    /// <summary>
    /// The domain table of the kinds of <see cref="Conversion.PcmRate"/>
    /// </summary>
    public const string PcmRateModes = "pcm_rate_modes";

    /// <summary>
    /// The domain table of the kinds of <see cref="Conversion.DsdRate"/>
    /// </summary>
    public const string DsdRateModes = "dsd_rate_modes";

    /// <summary>
    /// The domain table of the kinds of <see cref="Conversion.Depth"/>
    /// </summary>
    public const string DepthModes = "depth_modes";

    /// <summary>
    /// The domain table of the kinds of <see cref="Conversion.Dither"/>
    /// </summary>
    public const string DitherKinds = "dither_kinds";

    /// <summary>
    /// The domain table of <see cref="Conversion.ShapingFilter"/>
    /// </summary>
    public const string ShapingFilters = "shaping_filters";

    /// <summary>
    /// The domain table of <see cref="Conversion.ModulatorKind"/>
    /// </summary>
    public const string ModulatorKinds = "modulator_kinds";

    /// <summary>
    /// The domain table of the log levels of the players, <see cref="LuxHPA.Protocol.Messages.LogLevel"/>
    /// </summary>
    public const string PlayerLogLevels = "player_log_levels";

    /// <summary>
    /// The domain table of <see cref="Conversion.SdmFilter"/>
    /// </summary>
    public const string SdmFilters = "sdm_filters";

    /// <summary>
    /// The domain table of the kinds of <see cref="Impulses.ChannelRole"/>
    /// </summary>
    public const string ChannelRoles = "channel_roles";

    /// <summary>
    /// The domain table of the types of <see cref="Profiles.Element"/>
    /// </summary>
    public const string ElementTypes = "element_types";

    /// <summary>
    /// The domain table of <see cref="Profiles.EqShape"/>
    /// </summary>
    public const string EqShapes = "eq_shapes";

    /// <summary>
    /// The domain table of <see cref="Profiles.CrossfeedPreset"/>
    /// </summary>
    public const string CrossfeedPresets = "crossfeed_presets";

    /// <summary>
    /// The domain table of the backends of an output configuration
    /// </summary>
    public const string OutputBackends = "output_backends";

    /// <summary>
    /// The domain table of <see cref="LuxHPA.Protocol.Messages.VolumeControl"/>
    /// </summary>
    public const string VolumeControls = "volume_controls";

    /// <summary>
    /// The domain table of <see cref="LuxHPA.Protocol.Messages.DsdChoice"/>
    /// </summary>
    public const string DsdChoices = "dsd_choices";

    /// <summary>
    /// The domain table of <see cref="LuxHPA.Protocol.Messages.DeviceSample"/>
    /// </summary>
    public const string DeviceSamples = "device_samples";

    /// <summary>
    /// The domain table of <see cref="LuxHPA.Protocol.Messages.BufferRequestUnit"/>
    /// </summary>
    public const string BufferUnits = "buffer_units";

    /// <summary>
    /// The domain table of <see cref="LuxHPA.Protocol.Messages.PeriodRequestUnit"/>
    /// </summary>
    public const string PeriodUnits = "period_units";

    /// <summary>
    /// The domain table of the transfers of an output configuration that name one, of
    /// <see cref="LuxHPA.Protocol.Messages.OutputIo"/>
    /// </summary>
    public const string OutputIos = "output_ios";

    /// <summary>
    /// The transfer of <see cref="LuxHPA.Protocol.Messages.OutputIo.ReadWrite"/>
    /// </summary>
    public const string IoReadWrite = "read_write";

    /// <summary>
    /// The transfer of <see cref="LuxHPA.Protocol.Messages.OutputIo.MemoryMapped"/>
    /// </summary>
    public const string IoMemoryMapped = "memory_mapped";

    /// <summary>
    /// The mode of <see cref="Conversion.Mode.Automatic"/>
    /// </summary>
    public const string ModeAutomatic = "automatic";

    /// <summary>
    /// The mode of <see cref="Conversion.Mode.PerSource"/>
    /// </summary>
    public const string ModePerSource = "per_source";

    /// <summary>
    /// The mode of <see cref="Conversion.Mode.Opus"/>
    /// </summary>
    public const string ModeOpus = "opus";

    /// <summary>
    /// The PCM format
    /// </summary>
    public const string FormatPcm = "pcm";

    /// <summary>
    /// The DSD format
    /// </summary>
    public const string FormatDsd = "dsd";

    /// <summary>
    /// The PCM rate of <see cref="Conversion.PcmRate.Source"/>
    /// </summary>
    public const string PcmRateSource = "source";

    /// <summary>
    /// The PCM rate of <see cref="Conversion.PcmRate.DacMaximum"/>
    /// </summary>
    public const string PcmRateDacMaximum = "dac_maximum";

    /// <summary>
    /// The PCM rate of <see cref="Conversion.PcmRate.FamilyMaximum"/>
    /// </summary>
    public const string PcmRateFamilyMaximum = "family_maximum";

    /// <summary>
    /// The PCM rate of <see cref="Conversion.PcmRate.Fixed"/>
    /// </summary>
    public const string PcmRateFixed = "fixed";

    /// <summary>
    /// The DSD rate of <see cref="Conversion.DsdRate.Source"/>
    /// </summary>
    public const string DsdRateSource = "source";

    /// <summary>
    /// The DSD rate of <see cref="Conversion.DsdRate.DacMaximum"/>
    /// </summary>
    public const string DsdRateDacMaximum = "dac_maximum";

    /// <summary>
    /// The DSD rate of <see cref="Conversion.DsdRate.Fixed"/>
    /// </summary>
    public const string DsdRateFixed = "fixed";

    /// <summary>
    /// The depth of <see cref="Conversion.Depth.Automatic"/>
    /// </summary>
    public const string DepthAutomatic = "automatic";

    /// <summary>
    /// The depth of <see cref="Conversion.Depth.Fixed"/>
    /// </summary>
    public const string DepthFixed = "fixed";

    /// <summary>
    /// The dither of <see cref="Conversion.Dither.None"/>
    /// </summary>
    public const string DitherNone = "none";

    /// <summary>
    /// The dither of <see cref="Conversion.Dither.Tpdf"/>
    /// </summary>
    public const string DitherTpdf = "tpdf";

    /// <summary>
    /// The dither of <see cref="Conversion.Dither.SlopedTpdf"/>
    /// </summary>
    public const string DitherSlopedTpdf = "sloped_tpdf";

    /// <summary>
    /// The dither of <see cref="Conversion.Dither.NoiseShaping"/>
    /// </summary>
    public const string DitherNoiseShaping = "noise_shaping";

    /// <summary>
    /// The role of <see cref="Impulses.ChannelRole.EveryChannel"/>
    /// </summary>
    public const string RoleEveryChannel = "every_channel";

    /// <summary>
    /// The role of <see cref="Impulses.ChannelRole.Route"/>
    /// </summary>
    public const string RoleRoute = "route";

    /// <summary>
    /// The type of <see cref="Profiles.EqElement"/>
    /// </summary>
    public const string ElementEq = "eq";

    /// <summary>
    /// The type of <see cref="Profiles.FirElement"/>
    /// </summary>
    public const string ElementFir = "fir";

    /// <summary>
    /// The type of <see cref="Profiles.GainElement"/>
    /// </summary>
    public const string ElementGain = "gain";

    /// <summary>
    /// The type of <see cref="Profiles.DelayElement"/>
    /// </summary>
    public const string ElementDelay = "delay";

    /// <summary>
    /// The type of <see cref="Profiles.CrossfeedElement"/>
    /// </summary>
    public const string ElementCrossfeed = "crossfeed";

    /// <summary>
    /// The type of <see cref="Profiles.FirfitElement"/>
    /// </summary>
    public const string ElementFirfit = "firfit";

    /// <summary>
    /// The type of <see cref="Profiles.BiquadElement"/>
    /// </summary>
    public const string ElementBiquad = "biquad";

    #endregion

    #region Static fields

    /// <summary>
    /// The name of each backend an output configuration names, in <see cref="OutputBackends"/>: the native backends and
    /// the standard output of the tests
    /// </summary>
    public static readonly IReadOnlyDictionary<LuxHPA.Protocol.Messages.OutputBackend, string> BackendNames =
        new Dictionary<LuxHPA.Protocol.Messages.OutputBackend, string>
        {
            [LuxHPA.Protocol.Messages.OutputBackend.Alsa] = "alsa",
            [LuxHPA.Protocol.Messages.OutputBackend.Oss] = "oss",
            [LuxHPA.Protocol.Messages.OutputBackend.CoreAudio] = "coreaudio",
            [LuxHPA.Protocol.Messages.OutputBackend.Wasapi] = "wasapi",
            [LuxHPA.Protocol.Messages.OutputBackend.Asio] = "asio",
            [LuxHPA.Protocol.Messages.OutputBackend.Stdout] = "stdout",
        };

    #endregion

    #region Properties

    /// <inheritdoc/>
    protected override string Name => "engine";

    /// <inheritdoc/>
    protected override IReadOnlyList<SchemaStep> Steps { get; } =
    [
        new SchemaStep(
        [
            @"CREATE TABLE IF NOT EXISTS conversion_modes (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO conversion_modes (name) VALUES ('automatic'), ('per_source'), ('opus')",
            @"CREATE TABLE IF NOT EXISTS player_log_levels (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO player_log_levels (name) VALUES ('error'), ('warn'), ('info'), ('debug')",
            @"CREATE TABLE IF NOT EXISTS audio_formats (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO audio_formats (name) VALUES ('pcm'), ('dsd')",
            @"CREATE TABLE IF NOT EXISTS resampler_qualities (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO resampler_qualities (name) VALUES ('quick'), ('low'), ('medium'), ('generic'), ('high'), ('extreme'), ('very_high'), ('ultra'), ('float'), ('dd')",
            @"CREATE TABLE IF NOT EXISTS resampler_phases (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO resampler_phases (name) VALUES ('linear'), ('intermediate'), ('minimum')",
            @"CREATE TABLE IF NOT EXISTS pcm_rate_modes (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO pcm_rate_modes (name) VALUES ('source'), ('dac_maximum'), ('family_maximum'), ('fixed')",
            @"CREATE TABLE IF NOT EXISTS dsd_rate_modes (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO dsd_rate_modes (name) VALUES ('source'), ('dac_maximum'), ('fixed')",
            @"CREATE TABLE IF NOT EXISTS depth_modes (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO depth_modes (name) VALUES ('automatic'), ('fixed')",
            @"CREATE TABLE IF NOT EXISTS dither_kinds (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO dither_kinds (name) VALUES ('none'), ('tpdf'), ('sloped_tpdf'), ('noise_shaping')",
            @"CREATE TABLE IF NOT EXISTS shaping_filters (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO shaping_filters (name) VALUES ('lipshitz'), ('f-weighted'), ('modified-e-weighted'), ('improved-e-weighted'), ('gesemann'), ('shibata'), ('low-shibata'), ('high-shibata'), ('shibata-A0'), ('shibata-A1'), ('shibata-A2'), ('shibata-A3'), ('shibata-A4'), ('shibata-A5'), ('shibata-A6'), ('shibata-B0'), ('shibata-B1'), ('shibata-B2'), ('shibata-B3'), ('shibata-B4'), ('shibata-B5'), ('shibata-B6')",
            @"CREATE TABLE IF NOT EXISTS modulator_kinds (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO modulator_kinds (name) VALUES ('sdm'), ('sdm_vulkan')",
            @"CREATE TABLE IF NOT EXISTS sdm_filters (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO sdm_filters (name) VALUES ('default'), ('sdm-4'), ('sdm-5'), ('sdm-6'), ('sdm-7'), ('sdm-8'), ('clans-4'), ('clans-5'), ('clans-6'), ('clans-7'), ('clans-8')",
            @"CREATE TABLE IF NOT EXISTS channel_roles (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO channel_roles (name) VALUES ('every_channel'), ('route')",
            @"CREATE TABLE IF NOT EXISTS element_types (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO element_types (name) VALUES ('eq'), ('fir'), ('gain'), ('delay'), ('crossfeed'), ('firfit'), ('biquad')",
            @"CREATE TABLE IF NOT EXISTS eq_shapes (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO eq_shapes (name) VALUES ('peak'), ('low_shelf'), ('high_shelf'), ('high_pass'), ('low_pass'), ('notch'), ('all_pass')",
            @"CREATE TABLE IF NOT EXISTS crossfeed_presets (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO crossfeed_presets (name) VALUES ('bauer'), ('chu_moy'), ('meier'), ('custom')",
            @"CREATE TABLE IF NOT EXISTS profiles (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                profile_key TEXT NOT NULL UNIQUE,
                revision INTEGER NOT NULL,
                name TEXT NOT NULL,
                auto_headroom INTEGER NOT NULL,
                headroom_db REAL NOT NULL,
                updated_at INTEGER NOT NULL
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS registered_players (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                player_key TEXT NOT NULL UNIQUE,
                mac BLOB NOT NULL UNIQUE,
                display_name TEXT NOT NULL,
                profile_id INTEGER REFERENCES profiles(id),
                pending_volume_left INTEGER,
                pending_volume_right INTEGER,
                bit_perfect INTEGER NOT NULL,
                conversion_mode_id INTEGER NOT NULL REFERENCES conversion_modes(id),
                opus_bitrate_kbps INTEGER,
                log_level_id INTEGER NOT NULL REFERENCES player_log_levels(id)
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS player_conversion_sections (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                player_id INTEGER NOT NULL REFERENCES registered_players(id) ON DELETE CASCADE,
                source_format_id INTEGER NOT NULL REFERENCES audio_formats(id),
                output_format_id INTEGER NOT NULL REFERENCES audio_formats(id),
                resampler_quality_id INTEGER NOT NULL REFERENCES resampler_qualities(id),
                resampler_phase_id INTEGER NOT NULL REFERENCES resampler_phases(id),
                UNIQUE (player_id, source_format_id)
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS player_pcm_outputs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                section_id INTEGER NOT NULL UNIQUE REFERENCES player_conversion_sections(id) ON DELETE CASCADE,
                pcm_rate_mode_id INTEGER NOT NULL REFERENCES pcm_rate_modes(id),
                rate_hz INTEGER,
                rate_limit_hz INTEGER,
                depth_mode_id INTEGER NOT NULL REFERENCES depth_modes(id),
                depth_bits INTEGER,
                dither_kind_id INTEGER NOT NULL REFERENCES dither_kinds(id),
                dither_when_needed INTEGER NOT NULL,
                shaping_filter_id INTEGER REFERENCES shaping_filters(id)
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS player_dsd_outputs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                section_id INTEGER NOT NULL UNIQUE REFERENCES player_conversion_sections(id) ON DELETE CASCADE,
                dsd_rate_mode_id INTEGER NOT NULL REFERENCES dsd_rate_modes(id),
                rate_hz INTEGER,
                modulator_kind_id INTEGER NOT NULL REFERENCES modulator_kinds(id),
                sdm_filter_id INTEGER NOT NULL REFERENCES sdm_filters(id),
                trellis_order INTEGER,
                trellis_paths INTEGER,
                trellis_latency INTEGER
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS fir_impulses (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                impulse_key TEXT NOT NULL UNIQUE,
                name TEXT NOT NULL,
                channels INTEGER NOT NULL,
                created_at INTEGER NOT NULL DEFAULT (unixepoch())
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS fir_impulse_channels (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                impulse_id INTEGER NOT NULL REFERENCES fir_impulses(id) ON DELETE CASCADE,
                file_channel INTEGER NOT NULL,
                channel_role_id INTEGER NOT NULL REFERENCES channel_roles(id),
                input_channel INTEGER,
                output_channel INTEGER,
                UNIQUE (impulse_id, file_channel)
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
            @"CREATE TABLE IF NOT EXISTS profile_elements (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                profile_id INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
                position INTEGER NOT NULL,
                element_key TEXT NOT NULL,
                name TEXT NOT NULL,
                bypass INTEGER NOT NULL,
                element_type_id INTEGER NOT NULL REFERENCES element_types(id),
                all_channels INTEGER,
                UNIQUE (profile_id, position),
                UNIQUE (profile_id, element_key)
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS profile_element_channels (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                element_id INTEGER NOT NULL REFERENCES profile_elements(id) ON DELETE CASCADE,
                position INTEGER NOT NULL,
                channel INTEGER NOT NULL,
                UNIQUE (element_id, position)
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS profile_eq_elements (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                element_id INTEGER NOT NULL UNIQUE REFERENCES profile_elements(id) ON DELETE CASCADE,
                eq_shape_id INTEGER NOT NULL REFERENCES eq_shapes(id),
                frequency_hz REAL NOT NULL,
                q REAL NOT NULL,
                gain_db REAL
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS profile_fir_elements (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                element_id INTEGER NOT NULL UNIQUE REFERENCES profile_elements(id) ON DELETE CASCADE,
                impulse_id INTEGER NOT NULL REFERENCES fir_impulses(id) ON DELETE RESTRICT
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS profile_gain_elements (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                element_id INTEGER NOT NULL UNIQUE REFERENCES profile_elements(id) ON DELETE CASCADE,
                gain_db REAL NOT NULL
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS profile_delay_elements (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                element_id INTEGER NOT NULL UNIQUE REFERENCES profile_elements(id) ON DELETE CASCADE,
                delay_ms REAL NOT NULL
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS profile_crossfeed_elements (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                element_id INTEGER NOT NULL UNIQUE REFERENCES profile_elements(id) ON DELETE CASCADE,
                crossfeed_preset_id INTEGER NOT NULL REFERENCES crossfeed_presets(id),
                cutoff_hz REAL NOT NULL,
                feed_db REAL NOT NULL
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS profile_firfit_knots (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                element_id INTEGER NOT NULL REFERENCES profile_elements(id) ON DELETE CASCADE,
                position INTEGER NOT NULL,
                frequency_hz REAL NOT NULL,
                gain_db REAL NOT NULL,
                UNIQUE (element_id, position)
            ) STRICT",
            @"CREATE TABLE IF NOT EXISTS profile_biquad_elements (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                element_id INTEGER NOT NULL UNIQUE REFERENCES profile_elements(id) ON DELETE CASCADE,
                b0 REAL NOT NULL,
                b1 REAL NOT NULL,
                b2 REAL NOT NULL,
                a0 REAL NOT NULL,
                a1 REAL NOT NULL,
                a2 REAL NOT NULL
            ) STRICT",
        ]),
        // The output configuration LuxDSP gives the players it configures: the player row is rebuilt, with its id
        // kept for the tables that refer to it, to take a name that a player to activate does not have yet
        new SchemaStep(
        [
            @"CREATE TABLE IF NOT EXISTS output_backends (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO output_backends (name) VALUES ('alsa'), ('oss'), ('coreaudio'), ('wasapi'), ('asio'), ('stdout')",
            @"CREATE TABLE IF NOT EXISTS volume_controls (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO volume_controls (name) VALUES ('software'), ('hardware'), ('fixed')",
            @"CREATE TABLE IF NOT EXISTS dsd_choices (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO dsd_choices (name) VALUES ('dop'), ('dop24'), ('dop24_3'), ('native'), ('u8'), ('u16le'), ('u16be'), ('u32le'), ('u32be')",
            @"CREATE TABLE IF NOT EXISTS device_samples (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO device_samples (name) VALUES ('s16_le'), ('s16_be'), ('s24_packed_le'), ('s24_packed_be'), ('s24_in32_le'), ('s32_le'), ('s32_be'), ('f32_le')",
            @"CREATE TABLE IF NOT EXISTS buffer_units (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO buffer_units (name) VALUES ('milliseconds'), ('frames')",
            @"CREATE TABLE IF NOT EXISTS period_units (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO period_units (name) VALUES ('count'), ('frames')",
            @"CREATE TABLE IF NOT EXISTS output_ios (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE
            ) STRICT",
            "INSERT INTO output_ios (name) VALUES ('read_write'), ('memory_mapped')",
            @"CREATE TABLE registered_players_rebuilt (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                player_key TEXT NOT NULL UNIQUE,
                mac BLOB NOT NULL UNIQUE,
                display_name TEXT,
                profile_id INTEGER REFERENCES profiles(id),
                pending_volume_left INTEGER,
                pending_volume_right INTEGER,
                bit_perfect INTEGER NOT NULL,
                conversion_mode_id INTEGER NOT NULL REFERENCES conversion_modes(id),
                opus_bitrate_kbps INTEGER,
                log_level_id INTEGER NOT NULL REFERENCES player_log_levels(id),
                self_configured INTEGER NOT NULL,
                output_backend_id INTEGER REFERENCES output_backends(id),
                device_key TEXT,
                device_name TEXT,
                volume_control_id INTEGER REFERENCES volume_controls(id),
                mixer_name TEXT,
                mixer_index INTEGER,
                mixer_key TEXT,
                dsd_choice_id INTEGER REFERENCES dsd_choices(id),
                exclusive INTEGER,
                max_rate_hz INTEGER,
                output_buffer_kib INTEGER,
                device_buffer INTEGER,
                device_buffer_unit_id INTEGER REFERENCES buffer_units(id),
                device_period INTEGER,
                device_period_unit_id INTEGER REFERENCES period_units(id),
                device_sample_id INTEGER REFERENCES device_samples(id),
                output_io_id INTEGER REFERENCES output_ios(id),
                alsa_double_open INTEGER,
                alsa_pcm_bridge INTEGER,
                realtime_priority INTEGER,
                rate_change_delay_ms INTEGER,
                dsd_switch_delay_ms INTEGER,
                idle_close_seconds INTEGER
            ) STRICT",
            @"INSERT INTO registered_players_rebuilt (id, player_key, mac, display_name, profile_id, pending_volume_left, pending_volume_right,
                bit_perfect, conversion_mode_id, opus_bitrate_kbps, log_level_id, self_configured)
            SELECT id, player_key, mac, display_name, profile_id, pending_volume_left, pending_volume_right,
                bit_perfect, conversion_mode_id, opus_bitrate_kbps, log_level_id, 0
            FROM registered_players",
            // The rebuilt table takes the counter of the old one, so the ids of deleted players are never given again
            "DELETE FROM sqlite_sequence WHERE name = 'registered_players_rebuilt'",
            "INSERT INTO sqlite_sequence (name, seq) SELECT 'registered_players_rebuilt', seq FROM sqlite_sequence WHERE name = 'registered_players'",
            "DROP TABLE registered_players",
            "ALTER TABLE registered_players_rebuilt RENAME TO registered_players",
            @"CREATE TABLE IF NOT EXISTS player_output_rates (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                player_id INTEGER NOT NULL REFERENCES registered_players(id) ON DELETE CASCADE,
                rate_hz INTEGER NOT NULL,
                UNIQUE (player_id, rate_hz)
            ) STRICT",
        ]),
        // The equalizer curves stored before keep the length they were designed with
        new SchemaStep(
        [
            @"CREATE TABLE IF NOT EXISTS profile_firfit_elements (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                element_id INTEGER NOT NULL UNIQUE REFERENCES profile_elements(id) ON DELETE CASCADE,
                taps INTEGER NOT NULL
            ) STRICT",
            @"INSERT INTO profile_firfit_elements (element_id, taps)
            SELECT e.id, 2047 FROM profile_elements AS e JOIN element_types AS t ON t.id = e.element_type_id WHERE t.name = 'firfit'",
        ]),
    ];

    /// <inheritdoc/>
    protected override IReadOnlyList<DomainTable> Domains { get; } =
    [
        new DomainTable(ConversionModes, [ModeAutomatic, ModePerSource, ModeOpus]),
        DomainTable.Of<LuxHPA.Protocol.Messages.LogLevel>(PlayerLogLevels),
        new DomainTable(AudioFormats, [FormatPcm, FormatDsd]),
        DomainTable.Of<Quality>(ResamplerQualities),
        DomainTable.Of<Phase>(ResamplerPhases),
        new DomainTable(PcmRateModes, [PcmRateSource, PcmRateDacMaximum, PcmRateFamilyMaximum, PcmRateFixed]),
        new DomainTable(DsdRateModes, [DsdRateSource, DsdRateDacMaximum, DsdRateFixed]),
        new DomainTable(DepthModes, [DepthAutomatic, DepthFixed]),
        new DomainTable(DitherKinds, [DitherNone, DitherTpdf, DitherSlopedTpdf, DitherNoiseShaping]),
        DomainTable.Of<ShapingFilter>(ShapingFilters),
        DomainTable.Of<ModulatorKind>(ModulatorKinds),
        DomainTable.Of<SdmFilter>(SdmFilters),
        new DomainTable(ChannelRoles, [RoleEveryChannel, RoleRoute]),
        new DomainTable(ElementTypes, [ElementEq, ElementFir, ElementGain, ElementDelay, ElementCrossfeed, ElementFirfit, ElementBiquad]),
        DomainTable.Of<EqShape>(EqShapes),
        DomainTable.Of<CrossfeedPreset>(CrossfeedPresets),
        new DomainTable(OutputBackends, [.. BackendNames.Values]),
        DomainTable.Of<LuxHPA.Protocol.Messages.VolumeControl>(VolumeControls),
        DomainTable.Of<LuxHPA.Protocol.Messages.DsdChoice>(DsdChoices),
        DomainTable.Of<LuxHPA.Protocol.Messages.DeviceSample>(DeviceSamples),
        DomainTable.Of<LuxHPA.Protocol.Messages.BufferRequestUnit>(BufferUnits),
        DomainTable.Of<LuxHPA.Protocol.Messages.PeriodRequestUnit>(PeriodUnits),
        new DomainTable(OutputIos, [IoReadWrite, IoMemoryMapped]),
    ];

    #endregion
}
