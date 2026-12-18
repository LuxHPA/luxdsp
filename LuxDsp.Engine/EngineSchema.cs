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
    ];

    #endregion
}
