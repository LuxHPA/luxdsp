// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Engine.Conversion;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;
using LuxHPA.Protocol.Messages;

namespace LuxDsp.Engine.Players;

/// <summary>
/// The saved settings of a player that registers: its name, its profile id, its conversion, the device gains the
/// source did not hold when it left, its log level and the output LuxDSP configures for it
/// </summary>
/// <param name="Name">The name of the player; <see langword="null"/> for a player LuxDSP has not named yet</param>
/// <param name="ProfileId">The id of the assigned profile</param>
/// <param name="Conversion">The saved conversion</param>
/// <param name="PendingVolume">The stored device gains, without a neutral volume</param>
/// <param name="LogLevel">The log level the player runs at</param>
/// <param name="Output">The saved output configuration; <see langword="null"/> until LuxDSP configures the player</param>
internal sealed record StoredPlayer(
    string? Name,
    string? ProfileId,
    PlayerConversion Conversion,
    PendingVolume? PendingVolume,
    LogLevel LogLevel,
    SavedOutput? Output);

/// <summary>
/// The name and the output configuration of a registered player
/// </summary>
/// <param name="Name">The name of the player; <see langword="null"/> for a player LuxDSP has not named yet</param>
/// <param name="SelfConfigured">The player configures its output itself</param>
/// <param name="Output">The saved output configuration; <see langword="null"/> until LuxDSP configures the player</param>
internal sealed record StoredOutput(string? Name, bool SelfConfigured, SavedOutput? Output);

/// <summary>
/// The saved settings of a registered player that the API edits
/// </summary>
/// <param name="ProfileId">The id of the assigned profile</param>
/// <param name="Conversion">The saved conversion</param>
internal sealed record StoredSettings(string? ProfileId, PlayerConversion Conversion);

/// <summary>
/// The outcome of a profile assignment in the store
/// </summary>
/// <param name="Profile">The assigned profile at its revision; <see langword="null"/> when the profile is removed</param>
/// <param name="Error">Why the assignment failed</param>
internal sealed record StoredAssignment(ProfileAssignment? Profile, AssignmentError? Error);

/// <summary>
/// The <c>registered_players</c> table with the conversion of each player, in its columns and in the sections of
/// <c>player_conversion_sections</c>, the output configuration of each player LuxDSP configures, in its columns and in
/// the rates of <c>player_output_rates</c>, and the revisions of the <c>profiles</c> it refers to
/// </summary>
internal sealed class PlayerStore : SqliteStore
{
    #region Constructor

    /// <summary>
    /// The registered players of <paramref name="database"/>
    /// </summary>
    /// <param name="database">The database of the registered players</param>
    public PlayerStore(SqliteDatabase database)
        : base(database)
    {
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Inserts the player's row, or updates who configures it, and returns its saved settings; <see langword="null"/>
    /// when the MAC belongs to another id. A player that configures itself renames its row with the name it declares;
    /// LuxDSP names the players it configures
    /// </summary>
    /// <param name="playerId">The player id</param>
    /// <param name="name">The name the player declared; <see langword="null"/> for a player LuxDSP configures</param>
    /// <param name="selfConfigured">The player configures its output itself</param>
    /// <param name="mac">The MAC derived from the player id</param>
    /// <param name="cancellation">Cancels the registration</param>
    /// <returns>The saved settings of the player; <see langword="null"/> when the MAC belongs to another id</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<StoredPlayer?> RegisterAsync(string playerId, string? name, bool selfConfigured, byte[] mac, CancellationToken cancellation)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteTransaction transaction = connection.BeginTransaction();
        await using (SqliteCommand owner = Command(connection, transaction, "SELECT player_key FROM registered_players WHERE mac = $mac", new CommandParameter("$mac", mac)))
        {
            if (await owner.ExecuteScalarAsync(cancellation) is string id && id != playerId)
            {
                await transaction.RollbackAsync(cancellation);
                return null;
            }
        }
        // A new player has the default conversion and logs at info; a known one keeps its own
        await using SqliteCommand upsert = Command(
            connection,
            transaction,
            @"INSERT INTO registered_players (player_key, mac, display_name, bit_perfect, conversion_mode_id, log_level_id, self_configured)
                VALUES ($player, $mac, $name, $bitPerfect, $mode, $level, $selfConfigured)
            ON CONFLICT(player_key) DO UPDATE SET
                display_name = COALESCE(excluded.display_name, registered_players.display_name),
                self_configured = excluded.self_configured
            RETURNING id, mac, (SELECT profile_key FROM profiles WHERE id = profile_id), pending_volume_left, pending_volume_right,
                bit_perfect, conversion_mode_id, opus_bitrate_kbps, log_level_id, display_name",
            new CommandParameter("$player", playerId),
            new CommandParameter("$mac", mac),
            new CommandParameter("$name", name),
            new CommandParameter("$selfConfigured", selfConfigured),
            new CommandParameter("$bitPerfect", PlayerConversion.Default.BitPerfect),
            new CommandParameter("$mode", this.Domains.Id(EngineSchema.ConversionModes, EngineSchema.ModeAutomatic)),
            new CommandParameter("$level", this.Domains.Id(EngineSchema.PlayerLogLevels, LogLevel.Info)));
        long rowId;
        string? profileId;
        PendingVolume? pendingVolume = null;
        ConversionRow conversion;
        LogLevel logLevel;
        string? displayName;
        await using (SqliteDataReader row = await upsert.ExecuteReaderAsync(cancellation))
        {
            await row.ReadAsync(cancellation);
            if (!((byte[])row.GetValue(1)).AsSpan().SequenceEqual(mac))
            {
                await row.DisposeAsync();
                await transaction.RollbackAsync(cancellation);
                return null;
            }
            rowId = row.GetInt64(0);
            profileId = row.IsDBNull(2) ? null : row.GetString(2);
            if (!row.IsDBNull(3) && !row.IsDBNull(4))
                pendingVolume = new PendingVolume(row.GetInt32(3), row.GetInt32(4), null);
            conversion = new ConversionRow(row.GetInt64(5) != 0, row.GetInt64(6), row.IsDBNull(7) ? null : row.GetInt64(7));
            logLevel = this.Domains.Value<LogLevel>(EngineSchema.PlayerLogLevels, row.GetInt64(8));
            displayName = row.IsDBNull(9) ? null : row.GetString(9);
        }
        StoredPlayer stored = new StoredPlayer(
            displayName,
            profileId,
            await this.ReadConversionAsync(connection, transaction, rowId, conversion, cancellation),
            pendingVolume,
            logLevel,
            await this.ReadOutputAsync(connection, transaction, rowId, cancellation));
        await transaction.CommitAsync(cancellation);
        return stored;
    }

    /// <summary>
    /// The profile <paramref name="profileId"/> at its current revision; <see langword="null"/> when it does not exist
    /// </summary>
    /// <param name="profileId">The profile id</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The profile at its current revision; <see langword="null"/> when it does not exist</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<ProfileAssignment?> ProfileAsync(string profileId, CancellationToken cancellation)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        return await ReadProfileAsync(connection, profileId, cancellation);
    }

    /// <summary>
    /// Assigns the profile <paramref name="profileId"/> to the player, or removes it with <see langword="null"/>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="profileId">The profile; <see langword="null"/> removes the assigned one</param>
    /// <param name="cancellation">Cancels the assignment</param>
    /// <returns>The assigned profile, or why the assignment failed</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<StoredAssignment> AssignProfileAsync(string playerId, string? profileId, CancellationToken cancellation)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        ProfileAssignment? profile = null;
        if (profileId is not null)
        {
            profile = await ReadProfileAsync(connection, profileId, cancellation);
            if (profile is null)
                return new StoredAssignment(null, AssignmentError.ProfileNotFound);
        }
        await using SqliteCommand update = Command(
            connection,
            null,
            "UPDATE registered_players SET profile_id = (SELECT id FROM profiles WHERE profile_key = $profile) WHERE player_key = $player",
            new CommandParameter("$profile", profileId),
            new CommandParameter("$player", playerId));
        if (await update.ExecuteNonQueryAsync(cancellation) != 1)
            return new StoredAssignment(null, AssignmentError.PlayerNotFound);
        return new StoredAssignment(profile, null);
    }

    /// <summary>
    /// The saved profile id and conversion of a player; <see langword="null"/> when it is not registered
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The saved profile id and conversion; <see langword="null"/> when the player is not registered</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<StoredSettings?> SettingsAsync(string playerId, CancellationToken cancellation)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        // One read transaction: the columns and the sections of the conversion are of the same moment
        await using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        long id;
        string? profileId;
        ConversionRow conversion;
        await using (SqliteCommand read = Command(
            connection,
            transaction,
            @"SELECT id, (SELECT profile_key FROM profiles WHERE id = profile_id), bit_perfect, conversion_mode_id, opus_bitrate_kbps
            FROM registered_players WHERE player_key = $player",
            new CommandParameter("$player", playerId)))
        await using (SqliteDataReader reader = await read.ExecuteReaderAsync(cancellation))
        {
            if (!await reader.ReadAsync(cancellation))
                return null;
            id = reader.GetInt64(0);
            profileId = reader.IsDBNull(1) ? null : reader.GetString(1);
            conversion = new ConversionRow(reader.GetInt64(2) != 0, reader.GetInt64(3), reader.IsDBNull(4) ? null : reader.GetInt64(4));
        }
        return new StoredSettings(profileId, await this.ReadConversionAsync(connection, transaction, id, conversion, cancellation));
    }

    /// <summary>
    /// Saves the conversion of a player; returns whether the player is registered
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="conversion">The conversion</param>
    /// <param name="cancellation">Cancels the save</param>
    /// <returns>Whether the player is registered</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<bool> SetConversionAsync(string playerId, PlayerConversion conversion, CancellationToken cancellation)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteTransaction transaction = connection.BeginTransaction();
        if (!await this.WriteConversionAsync(connection, transaction, playerId, conversion, cancellation))
            return false;
        await transaction.CommitAsync(cancellation);
        return true;
    }

    /// <summary>
    /// The saved log level of a player; <see langword="null"/> when it is not registered
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The saved log level; <see langword="null"/> when the player is not registered</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<LogLevel?> LogLevelAsync(string playerId, CancellationToken cancellation)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand read = Command(
            connection,
            null,
            "SELECT log_level_id FROM registered_players WHERE player_key = $player",
            new CommandParameter("$player", playerId));
        return await read.ExecuteScalarAsync(cancellation) is long id ? this.Domains.Value<LogLevel>(EngineSchema.PlayerLogLevels, id) : null;
    }

    /// <summary>
    /// Saves the log level of a player; returns whether the player is registered
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="level">The log level</param>
    /// <param name="cancellation">Cancels the save</param>
    /// <returns>Whether the player is registered</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<bool> SetLogLevelAsync(string playerId, LogLevel level, CancellationToken cancellation)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand update = Command(
            connection,
            null,
            "UPDATE registered_players SET log_level_id = $level WHERE player_key = $player",
            new CommandParameter("$level", this.Domains.Id(EngineSchema.PlayerLogLevels, level)),
            new CommandParameter("$player", playerId));
        return await update.ExecuteNonQueryAsync(cancellation) != 0;
    }

    /// <summary>
    /// Stores the device gains of a player that the source does not hold yet, or clears them with
    /// <see langword="null"/>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="left">The left gain</param>
    /// <param name="right">The right gain</param>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task SetPendingVolumeAsync(string playerId, int? left, int? right)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand update = Command(
            connection,
            null,
            "UPDATE registered_players SET pending_volume_left = $left, pending_volume_right = $right WHERE player_key = $player",
            new CommandParameter("$left", left),
            new CommandParameter("$right", right),
            new CommandParameter("$player", playerId));
        await update.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// The name and the output configuration of a player; <see langword="null"/> when it is not registered
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The name and the output configuration; <see langword="null"/> when the player is not registered</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<StoredOutput?> OutputConfigAsync(string playerId, CancellationToken cancellation)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        // One read transaction: the columns and the rates of the configuration are of the same moment
        await using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        long id;
        string? name;
        bool selfConfigured;
        await using (SqliteCommand read = Command(
            connection,
            transaction,
            "SELECT id, display_name, self_configured FROM registered_players WHERE player_key = $player",
            new CommandParameter("$player", playerId)))
        await using (SqliteDataReader reader = await read.ExecuteReaderAsync(cancellation))
        {
            if (!await reader.ReadAsync(cancellation))
                return null;
            id = reader.GetInt64(0);
            name = reader.IsDBNull(1) ? null : reader.GetString(1);
            selfConfigured = reader.GetInt64(2) != 0;
        }
        return new StoredOutput(name, selfConfigured, await this.ReadOutputAsync(connection, transaction, id, cancellation));
    }

    /// <summary>
    /// Saves the name and the output configuration of a player, the rates of the configuration in place of the stored
    /// ones; returns whether the player is registered
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="name">The name of the player</param>
    /// <param name="output">The output configuration</param>
    /// <param name="cancellation">Cancels the save</param>
    /// <returns>Whether the player is registered</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<bool> SaveOutputConfigAsync(string playerId, string name, SavedOutput output, CancellationToken cancellation)
    {
        OutputConfig config = output.Config;
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteTransaction transaction = connection.BeginTransaction();
        long id;
        await using (SqliteCommand update = Command(
            connection,
            transaction,
            @"UPDATE registered_players SET display_name = $name, output_backend_id = $backend, device_key = $device,
                device_name = $deviceName, volume_control_id = $volume, mixer_name = $mixerName, mixer_index = $mixerIndex,
                mixer_key = $mixerKey, dsd_choice_id = $dsd, exclusive = $exclusive, max_rate_hz = $maxRate,
                output_buffer_kib = $outputBuffer, device_buffer = $deviceBuffer, device_buffer_unit_id = $deviceBufferUnit,
                device_period = $devicePeriod, device_period_unit_id = $devicePeriodUnit, device_sample_id = $sample,
                output_io_id = $io, alsa_double_open = $doubleOpen, alsa_pcm_bridge = $pcmBridge,
                realtime_priority = $priority, rate_change_delay_ms = $rateDelay, dsd_switch_delay_ms = $dsdDelay,
                idle_close_seconds = $idleClose
            WHERE player_key = $player RETURNING id",
            new CommandParameter("$name", name),
            new CommandParameter("$backend", this.Domains.Id(EngineSchema.OutputBackends, EngineSchema.BackendNames[config.Device.Backend])),
            new CommandParameter("$device", config.Device.Id),
            new CommandParameter("$deviceName", output.DeviceName),
            new CommandParameter("$volume", this.Domains.Id(EngineSchema.VolumeControls, config.Volume)),
            new CommandParameter("$mixerName", config.Mixer?.Name),
            new CommandParameter("$mixerIndex", config.Mixer?.Index),
            new CommandParameter("$mixerKey", config.Mixer?.Id),
            new CommandParameter("$dsd", config.Dsd is DsdChoice dsd ? this.Domains.Id(EngineSchema.DsdChoices, dsd) : null),
            new CommandParameter("$exclusive", config.Access == DeviceAccess.Exclusive),
            new CommandParameter("$maxRate", config.MaxRateHz),
            new CommandParameter("$outputBuffer", config.OutputBufferKib),
            new CommandParameter("$deviceBuffer", config.DeviceBuffer?.Value),
            new CommandParameter("$deviceBufferUnit", config.DeviceBuffer is BufferRequest buffer ? this.Domains.Id(EngineSchema.BufferUnits, buffer.Unit) : null),
            new CommandParameter("$devicePeriod", config.DevicePeriod?.Value),
            new CommandParameter("$devicePeriodUnit", config.DevicePeriod is PeriodRequest period ? this.Domains.Id(EngineSchema.PeriodUnits, period.Unit) : null),
            new CommandParameter("$sample", config.PcmSample is DeviceSample sample ? this.Domains.Id(EngineSchema.DeviceSamples, sample) : null),
            // The transfer the device chooses is the absence of one
            new CommandParameter("$io", config.Io is OutputIo io && io != OutputIo.Auto ? this.Domains.Id(EngineSchema.OutputIos, io) : null),
            new CommandParameter("$doubleOpen", config.AlsaDoubleOpen),
            new CommandParameter("$pcmBridge", config.AlsaPcmBridge),
            new CommandParameter("$priority", config.RealtimePriority),
            new CommandParameter("$rateDelay", config.RateChangeDelayMs),
            new CommandParameter("$dsdDelay", config.DsdSwitchDelayMs),
            new CommandParameter("$idleClose", config.IdleCloseSeconds),
            new CommandParameter("$player", playerId)))
        {
            if (await update.ExecuteScalarAsync(cancellation) is not long row)
                return false;
            id = row;
        }
        await using (SqliteCommand delete = Command(connection, transaction, "DELETE FROM player_output_rates WHERE player_id = $player", new CommandParameter("$player", id)))
            await delete.ExecuteNonQueryAsync(cancellation);
        foreach (uint rate in (IEnumerable<uint>?)config.RatesHz ?? [])
        {
            await using SqliteCommand insert = Command(
                connection,
                transaction,
                "INSERT INTO player_output_rates (player_id, rate_hz) VALUES ($player, $rate)",
                new CommandParameter("$player", id),
                new CommandParameter("$rate", rate));
            await insert.ExecuteNonQueryAsync(cancellation);
        }
        await transaction.CommitAsync(cancellation);
        return true;
    }

    /// <summary>
    /// Every registered player, by name
    /// </summary>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The registered players, by name</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<List<RegisteredPlayer>> ListAsync(CancellationToken cancellation)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand read = Command(
            connection,
            null,
            @"SELECT player_key, display_name, (SELECT profile_key FROM profiles WHERE id = profile_id), self_configured, output_backend_id IS NOT NULL
            FROM registered_players ORDER BY COALESCE(display_name, player_key) COLLATE NOCASE, player_key");
        await using SqliteDataReader reader = await read.ExecuteReaderAsync(cancellation);
        List<RegisteredPlayer> players = new List<RegisteredPlayer>();
        while (await reader.ReadAsync(cancellation))
        {
            bool selfConfigured = reader.GetInt64(3) != 0;
            PlayerState state = PlayerState.SelfConfigured;
            if (!selfConfigured)
                state = reader.GetInt64(4) != 0 ? PlayerState.Active : PlayerState.ToActivate;
            players.Add(new RegisteredPlayer(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                state,
                selfConfigured));
        }
        return players;
    }

    /// <summary>
    /// Deletes the row of a player; returns whether it was registered
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the removal</param>
    /// <returns>Whether the player was registered</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<bool> DeleteAsync(string playerId, CancellationToken cancellation)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand delete = Command(connection, null, "DELETE FROM registered_players WHERE player_key = $player", new CommandParameter("$player", playerId));
        return await delete.ExecuteNonQueryAsync(cancellation) != 0;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The conversion of the player <paramref name="playerId"/> from the columns of its row and, for
    /// <see cref="Mode.PerSource"/>, from its sections
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the read</param>
    /// <param name="playerId">The id of the row of the player</param>
    /// <param name="row">The conversion columns of the row</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The conversion</returns>
    private async Task<PlayerConversion> ReadConversionAsync(SqliteConnection connection, SqliteTransaction transaction, long playerId, ConversionRow row, CancellationToken cancellation)
    {
        Mode mode;
        switch (this.Domains.Name(EngineSchema.ConversionModes, row.ModeId))
        {
            case EngineSchema.ModeAutomatic:
                mode = new Mode.Automatic();
                break;
            case EngineSchema.ModeOpus:
                mode = new Mode.Opus(checked((uint)row.OpusBitrateKbps!.Value));
                break;
            case EngineSchema.ModePerSource:
                Dictionary<string, Section> sections = new Dictionary<string, Section>();
                await using (SqliteCommand pcm = Command(
                    connection,
                    transaction,
                    @"SELECT s.source_format_id, s.resampler_quality_id, s.resampler_phase_id, o.pcm_rate_mode_id, o.rate_hz,
                        o.rate_limit_hz, o.depth_mode_id, o.depth_bits, o.dither_kind_id, o.dither_when_needed, o.shaping_filter_id
                    FROM player_conversion_sections AS s JOIN player_pcm_outputs AS o ON o.section_id = s.id
                    WHERE s.player_id = $player",
                    new CommandParameter("$player", playerId)))
                await using (SqliteDataReader reader = await pcm.ExecuteReaderAsync(cancellation))
                {
                    while (await reader.ReadAsync(cancellation))
                    {
                        PcmRate rate = this.Domains.Name(EngineSchema.PcmRateModes, reader.GetInt64(3)) switch
                        {
                            EngineSchema.PcmRateSource => new PcmRate.Source(),
                            EngineSchema.PcmRateDacMaximum => new PcmRate.DacMaximum(),
                            EngineSchema.PcmRateFamilyMaximum => new PcmRate.FamilyMaximum(),
                            _ => new PcmRate.Fixed(checked((uint)reader.GetInt64(4))),
                        };
                        Depth depth = this.Domains.Name(EngineSchema.DepthModes, reader.GetInt64(6)) == EngineSchema.DepthFixed
                            ? new Depth.Fixed(checked((ushort)reader.GetInt64(7)))
                            : new Depth.Automatic();
                        bool whenNeeded = reader.GetInt64(9) != 0;
                        Dither dither = this.Domains.Name(EngineSchema.DitherKinds, reader.GetInt64(8)) switch
                        {
                            EngineSchema.DitherNone => new Dither.None { WhenNeeded = whenNeeded },
                            EngineSchema.DitherTpdf => new Dither.Tpdf { WhenNeeded = whenNeeded },
                            EngineSchema.DitherSlopedTpdf => new Dither.SlopedTpdf { WhenNeeded = whenNeeded },
                            _ => new Dither.NoiseShaping(this.Domains.Value<ShapingFilter>(EngineSchema.ShapingFilters, reader.GetInt64(10))) { WhenNeeded = whenNeeded },
                        };
                        sections[this.Domains.Name(EngineSchema.AudioFormats, reader.GetInt64(0))] = new Section.Pcm
                        {
                            Rate = rate,
                            RateLimitHz = reader.IsDBNull(5) ? null : checked((uint)reader.GetInt64(5)),
                            Depth = depth,
                            Dither = dither,
                            Resampler = new Resampler(
                                this.Domains.Value<Quality>(EngineSchema.ResamplerQualities, reader.GetInt64(1)),
                                this.Domains.Value<Phase>(EngineSchema.ResamplerPhases, reader.GetInt64(2))),
                        };
                    }
                }
                await using (SqliteCommand dsd = Command(
                    connection,
                    transaction,
                    @"SELECT s.source_format_id, s.resampler_quality_id, s.resampler_phase_id, o.dsd_rate_mode_id, o.rate_hz,
                        o.modulator_kind_id, o.sdm_filter_id, o.trellis_order, o.trellis_paths, o.trellis_latency
                    FROM player_conversion_sections AS s JOIN player_dsd_outputs AS o ON o.section_id = s.id
                    WHERE s.player_id = $player",
                    new CommandParameter("$player", playerId)))
                await using (SqliteDataReader reader = await dsd.ExecuteReaderAsync(cancellation))
                {
                    while (await reader.ReadAsync(cancellation))
                    {
                        DsdRate rate = this.Domains.Name(EngineSchema.DsdRateModes, reader.GetInt64(3)) switch
                        {
                            EngineSchema.DsdRateSource => new DsdRate.Source(),
                            EngineSchema.DsdRateDacMaximum => new DsdRate.DacMaximum(),
                            _ => new DsdRate.Fixed(checked((uint)reader.GetInt64(4))),
                        };
                        Modulator modulator = new Modulator
                        {
                            Kind = this.Domains.Value<ModulatorKind>(EngineSchema.ModulatorKinds, reader.GetInt64(5)),
                            Filter = this.Domains.Value<SdmFilter>(EngineSchema.SdmFilters, reader.GetInt64(6)),
                            Trellis = reader.IsDBNull(7)
                                ? null
                                : new Trellis(checked((byte)reader.GetInt64(7)), checked((byte)reader.GetInt64(8)), checked((ushort)reader.GetInt64(9))),
                        };
                        sections[this.Domains.Name(EngineSchema.AudioFormats, reader.GetInt64(0))] =
                            new Section.Dsd(
                                rate,
                                modulator,
                                new Resampler(
                                    this.Domains.Value<Quality>(EngineSchema.ResamplerQualities, reader.GetInt64(1)),
                                    this.Domains.Value<Phase>(EngineSchema.ResamplerPhases, reader.GetInt64(2))));
                    }
                }
                mode = new Mode.PerSource(sections[EngineSchema.FormatPcm], sections[EngineSchema.FormatDsd]);
                break;
            default:
                throw new InvalidOperationException("unknown conversion mode");
        }
        return new PlayerConversion(row.BitPerfect, mode);
    }

    /// <summary>
    /// Writes <paramref name="conversion"/> as the conversion of the player <paramref name="playerKey"/>: the columns of
    /// its row, then its sections in place of the stored ones
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the write</param>
    /// <param name="playerKey">The player</param>
    /// <param name="conversion">The conversion</param>
    /// <param name="cancellation">Cancels the write</param>
    /// <returns>Whether the player is registered</returns>
    private async Task<bool> WriteConversionAsync(SqliteConnection connection, SqliteTransaction transaction, string playerKey, PlayerConversion conversion, CancellationToken cancellation)
    {
        string mode = conversion.Mode switch
        {
            Mode.Automatic => EngineSchema.ModeAutomatic,
            Mode.PerSource => EngineSchema.ModePerSource,
            Mode.Opus => EngineSchema.ModeOpus,
            _ => throw new InvalidOperationException("unknown conversion mode"),
        };
        long playerId;
        await using (SqliteCommand update = Command(
            connection,
            transaction,
            "UPDATE registered_players SET bit_perfect = $bitPerfect, conversion_mode_id = $mode, opus_bitrate_kbps = $opus WHERE player_key = $player RETURNING id",
            new CommandParameter("$bitPerfect", conversion.BitPerfect),
            new CommandParameter("$mode", this.Domains.Id(EngineSchema.ConversionModes, mode)),
            new CommandParameter("$opus", conversion.Mode is Mode.Opus opus ? opus.BitrateKbps : null),
            new CommandParameter("$player", playerKey)))
        {
            if (await update.ExecuteScalarAsync(cancellation) is not long id)
                return false;
            playerId = id;
        }
        await using (SqliteCommand delete = Command(connection, transaction, "DELETE FROM player_conversion_sections WHERE player_id = $player", new CommandParameter("$player", playerId)))
            await delete.ExecuteNonQueryAsync(cancellation);
        if (conversion.Mode is not Mode.PerSource perSource)
            return true;

        foreach (string source in new string[] { EngineSchema.FormatPcm, EngineSchema.FormatDsd })
        {
            Section section = source == EngineSchema.FormatPcm ? perSource.Pcm : perSource.Dsd;
            string outputFormat;
            Resampler resampler;
            switch (section)
            {
                case Section.Pcm pcmSection:
                    outputFormat = EngineSchema.FormatPcm;
                    resampler = pcmSection.Resampler;
                    break;
                case Section.Dsd dsdSection:
                    outputFormat = EngineSchema.FormatDsd;
                    resampler = dsdSection.Resampler;
                    break;
                default:
                    throw new InvalidOperationException("unknown conversion section");
            }
            long sectionId;
            await using (SqliteCommand insert = Command(
                connection,
                transaction,
                @"INSERT INTO player_conversion_sections (player_id, source_format_id, output_format_id, resampler_quality_id, resampler_phase_id)
                VALUES ($player, $source, $output, $quality, $phase) RETURNING id",
                new CommandParameter("$player", playerId),
                new CommandParameter("$source", this.Domains.Id(EngineSchema.AudioFormats, source)),
                new CommandParameter("$output", this.Domains.Id(EngineSchema.AudioFormats, outputFormat)),
                new CommandParameter("$quality", this.Domains.Id(EngineSchema.ResamplerQualities, resampler.Quality)),
                new CommandParameter("$phase", this.Domains.Id(EngineSchema.ResamplerPhases, resampler.Phase))))
            {
                sectionId = (long)(await insert.ExecuteScalarAsync(cancellation))!;
            }
            SqliteCommand output;
            switch (section)
            {
                case Section.Pcm pcm:
                    string rate = pcm.Rate switch
                    {
                        PcmRate.Source => EngineSchema.PcmRateSource,
                        PcmRate.DacMaximum => EngineSchema.PcmRateDacMaximum,
                        PcmRate.FamilyMaximum => EngineSchema.PcmRateFamilyMaximum,
                        PcmRate.Fixed => EngineSchema.PcmRateFixed,
                        _ => throw new InvalidOperationException("unknown PCM rate"),
                    };
                    string depth = pcm.Depth switch
                    {
                        Depth.Automatic => EngineSchema.DepthAutomatic,
                        Depth.Fixed => EngineSchema.DepthFixed,
                        _ => throw new InvalidOperationException("unknown depth"),
                    };
                    string dither = pcm.Dither switch
                    {
                        Dither.None => EngineSchema.DitherNone,
                        Dither.Tpdf => EngineSchema.DitherTpdf,
                        Dither.SlopedTpdf => EngineSchema.DitherSlopedTpdf,
                        Dither.NoiseShaping => EngineSchema.DitherNoiseShaping,
                        _ => throw new InvalidOperationException("unknown dither"),
                    };
                    output = Command(
                        connection,
                        transaction,
                        @"INSERT INTO player_pcm_outputs (section_id, pcm_rate_mode_id, rate_hz, rate_limit_hz, depth_mode_id, depth_bits,
                            dither_kind_id, dither_when_needed, shaping_filter_id)
                        VALUES ($section, $rate, $rateHz, $limit, $depth, $bits, $dither, $whenNeeded, $filter)",
                        new CommandParameter("$section", sectionId),
                        new CommandParameter("$rate", this.Domains.Id(EngineSchema.PcmRateModes, rate)),
                        new CommandParameter("$rateHz", pcm.Rate is PcmRate.Fixed fixedRate ? fixedRate.Hz : null),
                        new CommandParameter("$limit", pcm.RateLimitHz),
                        new CommandParameter("$depth", this.Domains.Id(EngineSchema.DepthModes, depth)),
                        new CommandParameter("$bits", pcm.Depth is Depth.Fixed fixedDepth ? fixedDepth.Bits : null),
                        new CommandParameter("$dither", this.Domains.Id(EngineSchema.DitherKinds, dither)),
                        new CommandParameter("$whenNeeded", pcm.Dither.WhenNeeded),
                        new CommandParameter("$filter", pcm.Dither is Dither.NoiseShaping shaping ? this.Domains.Id(EngineSchema.ShapingFilters, shaping.Filter) : null));
                    break;
                case Section.Dsd dsd:
                    string dsdRate = dsd.Rate switch
                    {
                        DsdRate.Source => EngineSchema.DsdRateSource,
                        DsdRate.DacMaximum => EngineSchema.DsdRateDacMaximum,
                        DsdRate.Fixed => EngineSchema.DsdRateFixed,
                        _ => throw new InvalidOperationException("unknown DSD rate"),
                    };
                    output = Command(
                        connection,
                        transaction,
                        @"INSERT INTO player_dsd_outputs (section_id, dsd_rate_mode_id, rate_hz, modulator_kind_id, sdm_filter_id,
                            trellis_order, trellis_paths, trellis_latency)
                        VALUES ($section, $rate, $rateHz, $modulator, $filter, $order, $paths, $latency)",
                        new CommandParameter("$section", sectionId),
                        new CommandParameter("$rate", this.Domains.Id(EngineSchema.DsdRateModes, dsdRate)),
                        new CommandParameter("$rateHz", dsd.Rate is DsdRate.Fixed fixedDsdRate ? fixedDsdRate.Hz : null),
                        new CommandParameter("$modulator", this.Domains.Id(EngineSchema.ModulatorKinds, dsd.Modulator.Kind)),
                        new CommandParameter("$filter", this.Domains.Id(EngineSchema.SdmFilters, dsd.Modulator.Filter)),
                        new CommandParameter("$order", dsd.Modulator.Trellis?.Order),
                        new CommandParameter("$paths", dsd.Modulator.Trellis?.Paths),
                        new CommandParameter("$latency", dsd.Modulator.Trellis?.Latency));
                    break;
                default:
                    throw new InvalidOperationException("unknown conversion section");
            }
            await using (output)
                await output.ExecuteNonQueryAsync(cancellation);
        }
        return true;
    }

    /// <summary>
    /// The saved output configuration of the player <paramref name="playerId"/>, from the columns of its row and the
    /// rates of <c>player_output_rates</c>; <see langword="null"/> until LuxDSP configures the player
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the read</param>
    /// <param name="playerId">The id of the row of the player</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The output configuration; <see langword="null"/> until LuxDSP configures the player</returns>
    private async Task<SavedOutput?> ReadOutputAsync(SqliteConnection connection, SqliteTransaction transaction, long playerId, CancellationToken cancellation)
    {
        List<uint> rates = new List<uint>();
        await using (SqliteCommand read = Command(
            connection,
            transaction,
            "SELECT rate_hz FROM player_output_rates WHERE player_id = $player ORDER BY rate_hz",
            new CommandParameter("$player", playerId)))
        await using (SqliteDataReader reader = await read.ExecuteReaderAsync(cancellation))
        {
            while (await reader.ReadAsync(cancellation))
                rates.Add(checked((uint)reader.GetInt64(0)));
        }
        await using SqliteCommand columns = Command(
            connection,
            transaction,
            @"SELECT output_backend_id, device_key, device_name, volume_control_id, mixer_name, mixer_index, mixer_key, dsd_choice_id,
                exclusive, max_rate_hz, output_buffer_kib, device_buffer, device_buffer_unit_id, device_period, device_period_unit_id,
                device_sample_id, output_io_id, alsa_double_open, alsa_pcm_bridge, realtime_priority, rate_change_delay_ms,
                dsd_switch_delay_ms, idle_close_seconds
            FROM registered_players WHERE id = $player AND output_backend_id IS NOT NULL",
            new CommandParameter("$player", playerId));
        await using SqliteDataReader row = await columns.ExecuteReaderAsync(cancellation);
        if (!await row.ReadAsync(cancellation))
            return null;
        string backend = this.Domains.Name(EngineSchema.OutputBackends, row.GetInt64(0));
        OutputConfig config = new OutputConfig
        {
            Device = new DeviceRef
            {
                Backend = EngineSchema.BackendNames.First(pair => pair.Value == backend).Key,
                Id = row.IsDBNull(1) ? null : row.GetString(1),
            },
            Volume = this.Domains.Value<VolumeControl>(EngineSchema.VolumeControls, row.GetInt64(3)),
            Mixer = row.IsDBNull(4)
                ? null
                : new MixerChoice
                {
                    Name = row.GetString(4),
                    Index = row.IsDBNull(5) ? null : checked((uint)row.GetInt64(5)),
                    Id = row.IsDBNull(6) ? null : row.GetString(6),
                },
            Dsd = row.IsDBNull(7) ? null : this.Domains.Value<DsdChoice>(EngineSchema.DsdChoices, row.GetInt64(7)),
            Access = row.GetInt64(8) != 0 ? DeviceAccess.Exclusive : DeviceAccess.Shared,
            MaxRateHz = row.IsDBNull(9) ? null : checked((uint)row.GetInt64(9)),
            RatesHz = rates.Count == 0 ? null : ValueList.Create<uint>([.. rates]),
            OutputBufferKib = row.IsDBNull(10) ? null : checked((uint)row.GetInt64(10)),
            DeviceBuffer = row.IsDBNull(11)
                ? null
                : new BufferRequest(this.Domains.Value<BufferRequestUnit>(EngineSchema.BufferUnits, row.GetInt64(12)), checked((uint)row.GetInt64(11))),
            DevicePeriod = row.IsDBNull(13)
                ? null
                : new PeriodRequest(this.Domains.Value<PeriodRequestUnit>(EngineSchema.PeriodUnits, row.GetInt64(14)), checked((uint)row.GetInt64(13))),
            PcmSample = row.IsDBNull(15) ? null : this.Domains.Value<DeviceSample>(EngineSchema.DeviceSamples, row.GetInt64(15)),
            Io = row.IsDBNull(16) ? null : this.Domains.Value<OutputIo>(EngineSchema.OutputIos, row.GetInt64(16)),
            AlsaDoubleOpen = row.GetInt64(17) != 0,
            AlsaPcmBridge = row.GetInt64(18) != 0,
            RealtimePriority = row.IsDBNull(19) ? null : checked((uint)row.GetInt64(19)),
            RateChangeDelayMs = checked((uint)row.GetInt64(20)),
            DsdSwitchDelayMs = checked((uint)row.GetInt64(21)),
            IdleCloseSeconds = row.IsDBNull(22) ? null : checked((uint)row.GetInt64(22)),
        };
        return new SavedOutput(config, row.IsDBNull(2) ? null : row.GetString(2));
    }

    /// <summary>
    /// The profile <paramref name="profileId"/> at its current revision, read on <paramref name="connection"/>;
    /// <see langword="null"/> when it does not exist
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="profileId">The profile id</param>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>The profile at its current revision; <see langword="null"/> when it does not exist</returns>
    private static async Task<ProfileAssignment?> ReadProfileAsync(SqliteConnection connection, string profileId, CancellationToken cancellation)
    {
        await using SqliteCommand read = Command(connection, null, "SELECT revision FROM profiles WHERE profile_key = $id", new CommandParameter("$id", profileId));
        if (await read.ExecuteScalarAsync(cancellation) is long revision)
            return new ProfileAssignment(profileId, revision);
        return null;
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// The conversion columns of a row of <c>registered_players</c>
    /// </summary>
    /// <param name="BitPerfect">The <c>bit_perfect</c> column</param>
    /// <param name="ModeId">The <c>conversion_mode_id</c> column</param>
    /// <param name="OpusBitrateKbps">The <c>opus_bitrate_kbps</c> column</param>
    private sealed record ConversionRow(bool BitPerfect, long ModeId, long? OpusBitrateKbps);

    #endregion
}
