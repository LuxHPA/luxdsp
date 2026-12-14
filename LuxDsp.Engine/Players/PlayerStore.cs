using Microsoft.Data.Sqlite;
using LuxDsp.Engine.Conversion;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;
using System.Text.Json;

namespace LuxDsp.Engine.Players;

/// <summary>
/// The saved settings of a player that registers: its profile id, its conversion, and the device gains the source
/// did not hold when it left
/// </summary>
/// <param name="ProfileId">The id of the assigned profile</param>
/// <param name="Conversion">The saved conversion</param>
/// <param name="PendingVolume">The stored device gains, without a neutral volume</param>
internal sealed record StoredPlayer(string? ProfileId, PlayerConversion Conversion, PendingVolume? PendingVolume);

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
/// The <c>registered_players</c> table, with the revisions of the <c>profiles</c> it refers to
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
    /// Inserts the player's row, or renames it, and returns its saved settings; <see langword="null"/> when the MAC
    /// belongs to another id
    /// </summary>
    /// <param name="playerId">The player id</param>
    /// <param name="name">The name the player declared</param>
    /// <param name="mac">The MAC derived from the player id</param>
    /// <param name="cancellation">Cancels the registration</param>
    /// <exception cref="SqliteException">The database failed</exception>
    /// <exception cref="JsonException">The stored conversion is invalid</exception>
    public async Task<StoredPlayer?> RegisterAsync(string playerId, string name, byte[] mac, CancellationToken cancellation)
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
        await using SqliteCommand upsert = Command(
            connection,
            transaction,
            "INSERT INTO registered_players (player_key, mac, display_name) VALUES ($player, $mac, $name) "
            + "ON CONFLICT(player_key) DO UPDATE SET display_name = excluded.display_name "
            + "RETURNING mac, (SELECT profile_key FROM profiles WHERE id = profile_id), conversion_json, pending_volume_left, pending_volume_right",
            new CommandParameter("$player", playerId),
            new CommandParameter("$mac", mac),
            new CommandParameter("$name", name));
        StoredPlayer stored;
        await using (SqliteDataReader row = await upsert.ExecuteReaderAsync(cancellation))
        {
            await row.ReadAsync(cancellation);
            if (!((byte[])row.GetValue(0)).AsSpan().SequenceEqual(mac))
            {
                await row.DisposeAsync();
                await transaction.RollbackAsync(cancellation);
                return null;
            }
            PendingVolume? pendingVolume = null;
            if (!row.IsDBNull(3) && !row.IsDBNull(4))
                pendingVolume = new PendingVolume(row.GetInt32(3), row.GetInt32(4), null);
            stored = new StoredPlayer(
                row.IsDBNull(1) ? null : row.GetString(1),
                JsonSerializer.Deserialize(row.GetString(2), EngineJsonContext.Relaxed.PlayerConversion)!,
                pendingVolume);
        }
        await transaction.CommitAsync(cancellation);
        return stored;
    }

    /// <summary>
    /// The profile <paramref name="profileId"/> at its current revision; <see langword="null"/> when it does not exist
    /// </summary>
    /// <param name="profileId">The profile id</param>
    /// <param name="cancellation">Cancels the read</param>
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
    /// <exception cref="SqliteException">The database failed</exception>
    /// <exception cref="JsonException">The stored conversion is invalid</exception>
    public async Task<StoredSettings?> SettingsAsync(string playerId, CancellationToken cancellation)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand read = Command(
            connection,
            null,
            "SELECT (SELECT profile_key FROM profiles WHERE id = profile_id), conversion_json FROM registered_players WHERE player_key = $player",
            new CommandParameter("$player", playerId));
        await using SqliteDataReader reader = await read.ExecuteReaderAsync(cancellation);
        if (!await reader.ReadAsync(cancellation))
            return null;
        return new StoredSettings(
            reader.IsDBNull(0) ? null : reader.GetString(0),
            JsonSerializer.Deserialize(reader.GetString(1), EngineJsonContext.Relaxed.PlayerConversion)!);
    }

    /// <summary>
    /// Saves the conversion of a player; returns whether the player is registered
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="conversion">The conversion</param>
    /// <param name="cancellation">Cancels the save</param>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<bool> SetConversionAsync(string playerId, PlayerConversion conversion, CancellationToken cancellation)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand update = Command(
            connection,
            null,
            "UPDATE registered_players SET conversion_json = $conversion WHERE player_key = $player",
            new CommandParameter("$conversion", JsonSerializer.Serialize(conversion, EngineJsonContext.Relaxed.PlayerConversion)),
            new CommandParameter("$player", playerId));
        return await update.ExecuteNonQueryAsync(cancellation) == 1;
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
    /// Every registered player, by name
    /// </summary>
    /// <param name="cancellation">Cancels the read</param>
    /// <exception cref="SqliteException">The database failed</exception>
    public async Task<List<RegisteredPlayer>> ListAsync(CancellationToken cancellation)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand read = Command(
            connection,
            null,
            "SELECT player_key, display_name, (SELECT profile_key FROM profiles WHERE id = profile_id) FROM registered_players ORDER BY display_name COLLATE NOCASE, player_key");
        await using SqliteDataReader reader = await read.ExecuteReaderAsync(cancellation);
        List<RegisteredPlayer> players = new List<RegisteredPlayer>();
        while (await reader.ReadAsync(cancellation))
            players.Add(new RegisteredPlayer(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        return players;
    }

    /// <summary>
    /// Deletes the row of a player; returns whether it was registered
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellation">Cancels the removal</param>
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
    /// The profile <paramref name="profileId"/> at its current revision, read on <paramref name="connection"/>;
    /// <see langword="null"/> when it does not exist
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="profileId">The profile id</param>
    /// <param name="cancellation">Cancels the read</param>
    private static async Task<ProfileAssignment?> ReadProfileAsync(SqliteConnection connection, string profileId, CancellationToken cancellation)
    {
        await using SqliteCommand read = Command(connection, null, "SELECT revision FROM profiles WHERE profile_key = $id", new CommandParameter("$id", profileId));
        if (await read.ExecuteScalarAsync(cancellation) is long revision)
            return new ProfileAssignment(profileId, revision);
        return null;
    }

    #endregion
}
