// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxHPA.Api;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The hash of the password of the remote access, the secret of the second factor and the wrong passwords and codes of
/// all clients, in their columns of <c>runtime_settings</c>, and the families of refresh tokens of the devices that
/// logged in through the proxy, in <c>remote_devices</c>. Times are Unix seconds; of a token only its SHA-256 is kept
/// </summary>
public sealed class RemoteAccessStore : SqliteStore
{
    #region Constructor

    /// <summary>
    /// Creates the store
    /// </summary>
    /// <param name="database">The database</param>
    public RemoteAccessStore(SqliteDatabase database)
        : base(database)
    {
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The hash of the password of the remote access
    /// </summary>
    /// <returns>The PHC string of the hash, or <see langword="null"/> when the password is not set</returns>
    public async Task<string?> PasswordHashAsync() =>
        await this.ScalarAsync("SELECT remote_password_hash FROM runtime_settings", CancellationToken.None) as string;

    /// <summary>
    /// Sets the hash of the password of the remote access and revokes every family not revoked yet, in one transaction
    /// </summary>
    /// <param name="hash">The PHC string of the hash</param>
    /// <param name="now">The time of the revocation</param>
    public async Task ReplacePasswordAsync(string hash, long now)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteTransaction transaction = connection.BeginTransaction();
        await using (SqliteCommand password = Command(
            connection,
            transaction,
            "UPDATE runtime_settings SET remote_password_hash = $hash",
            new CommandParameter("$hash", hash)))
        {
            await password.ExecuteNonQueryAsync();
        }
        await using (SqliteCommand revoke = Command(
            connection,
            transaction,
            "UPDATE remote_devices SET revoked_at = $now WHERE revoked_at IS NULL",
            new CommandParameter("$now", now)))
        {
            await revoke.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
    }

    /// <summary>
    /// The secret of the second factor
    /// </summary>
    /// <returns>The secret, or <see langword="null"/> when the second factor is not set</returns>
    public async Task<byte[]?> TotpSecretAsync() =>
        await this.ScalarAsync("SELECT totp_secret FROM runtime_settings", CancellationToken.None) as byte[];

    /// <summary>
    /// Sets the secret of the second factor, with the time step of the code that confirmed it as used
    /// </summary>
    /// <param name="secret">The secret</param>
    /// <param name="step">The time step of the code that confirmed it</param>
    public async Task SaveTotpAsync(byte[] secret, long step) =>
        await this.ExecuteAsync(
            "UPDATE runtime_settings SET totp_secret = $secret, totp_last_step = $step",
            CancellationToken.None,
            new CommandParameter("$secret", secret),
            new CommandParameter("$step", step));

    /// <summary>
    /// Records <paramref name="step"/> as the last time step used, unless a step as late or later was used already
    /// </summary>
    /// <param name="step">The time step of the code</param>
    /// <returns>Whether the step was not used yet</returns>
    public async Task<bool> UseTotpStepAsync(long step) =>
        await this.ExecuteAsync(
            "UPDATE runtime_settings SET totp_last_step = $step WHERE totp_last_step < $step",
            CancellationToken.None,
            new CommandParameter("$step", step)) == 1;

    /// <summary>
    /// Whether the wrong passwords or the wrong codes of all clients reach <paramref name="limit"/>
    /// </summary>
    /// <param name="limit">The wrong passwords, or the wrong codes, that close the login</param>
    /// <returns>Whether either count reaches the limit</returns>
    public async Task<bool> FailuresReachAsync(int limit) =>
        (long)(await this.ScalarAsync(
            "SELECT wrong_passwords >= $limit OR wrong_codes >= $limit FROM runtime_settings",
            CancellationToken.None,
            new CommandParameter("$limit", limit)))! == 1;

    /// <summary>
    /// Counts a wrong password, a wrong code, or both, among those of all clients
    /// </summary>
    /// <param name="password">The password was wrong</param>
    /// <param name="code">The code was wrong</param>
    public async Task CountFailureAsync(bool password, bool code) =>
        await this.ExecuteAsync(
            "UPDATE runtime_settings SET wrong_passwords = wrong_passwords + $password, wrong_codes = wrong_codes + $code",
            CancellationToken.None,
            new CommandParameter("$password", password ? 1 : 0),
            new CommandParameter("$code", code ? 1 : 0));

    /// <summary>
    /// Forgets the wrong passwords and codes of all clients
    /// </summary>
    public async Task ClearFailuresAsync() =>
        await this.ExecuteAsync("UPDATE runtime_settings SET wrong_passwords = 0, wrong_codes = 0", CancellationToken.None);

    /// <summary>
    /// Removes the second factor
    /// </summary>
    public async Task DeleteTotpAsync() =>
        await this.ExecuteAsync("UPDATE runtime_settings SET totp_secret = NULL, totp_last_step = NULL", CancellationToken.None);

    /// <summary>
    /// The family <paramref name="familyId"/>, revoked or not
    /// </summary>
    /// <param name="familyId">The id of the family</param>
    /// <returns>The family, or <see langword="null"/> when there is none</returns>
    public async Task<TokenFamily?> FamilyAsync(string familyId)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand command = Command(
            connection,
            null,
            "SELECT last_used_at, current_hash, previous_hash, previous_valid_until, revoked_at FROM remote_devices WHERE family_key = $family",
            new CommandParameter("$family", familyId));
        await using SqliteDataReader row = await command.ExecuteReaderAsync();
        if (!await row.ReadAsync())
            return null;
        return new TokenFamily(
            row.GetInt64(0),
            row.GetString(1),
            row.IsDBNull(2) ? null : row.GetString(2),
            row.IsDBNull(3) ? null : row.GetInt64(3),
            row.IsDBNull(4) ? null : row.GetInt64(4));
    }

    /// <summary>
    /// Adds the family of a device that logged in
    /// </summary>
    /// <param name="familyId">The id of the family</param>
    /// <param name="deviceName">The name of the device</param>
    /// <param name="address">The address of the device</param>
    /// <param name="currentHash">The hash of the first token</param>
    /// <param name="now">The time of the login</param>
    public async Task CreateFamilyAsync(string familyId, string deviceName, string address, string currentHash, long now) =>
        await this.ExecuteAsync(
            @"INSERT INTO remote_devices (family_key, device_name, created_at, last_used_at, last_ip, current_hash)
            VALUES ($family, $name, $now, $now, $ip, $hash)",
            CancellationToken.None,
            new CommandParameter("$family", familyId),
            new CommandParameter("$name", deviceName),
            new CommandParameter("$now", now),
            new CommandParameter("$ip", address),
            new CommandParameter("$hash", currentHash));

    /// <summary>
    /// Replaces the token of a family: <paramref name="previousHash"/> stays valid until
    /// <paramref name="previousValidUntil"/>
    /// </summary>
    /// <param name="familyId">The id of the family</param>
    /// <param name="currentHash">The hash of the new token</param>
    /// <param name="previousHash">The hash of the token replaced</param>
    /// <param name="previousValidUntil">Until when the token replaced is still taken</param>
    /// <param name="address">The address of the device</param>
    /// <param name="now">The time of the refresh</param>
    public async Task RotateAsync(string familyId, string currentHash, string previousHash, long previousValidUntil, string address, long now) =>
        await this.ExecuteAsync(
            @"UPDATE remote_devices SET current_hash = $current, previous_hash = $previous,
            previous_valid_until = $until, last_used_at = $now, last_ip = $ip WHERE family_key = $family",
            CancellationToken.None,
            new CommandParameter("$family", familyId),
            new CommandParameter("$current", currentHash),
            new CommandParameter("$previous", previousHash),
            new CommandParameter("$until", previousValidUntil),
            new CommandParameter("$now", now),
            new CommandParameter("$ip", address));

    /// <summary>
    /// Records that the device of a family used its session
    /// </summary>
    /// <param name="familyId">The id of the family</param>
    /// <param name="address">The address of the device; <see langword="null"/> keeps the last one seen</param>
    /// <param name="now">The time of the use</param>
    public async Task TouchAsync(string familyId, string? address, long now) =>
        await this.ExecuteAsync(
            @"UPDATE remote_devices SET last_used_at = $now, last_ip = COALESCE($ip, last_ip)
            WHERE family_key = $family AND revoked_at IS NULL",
            CancellationToken.None,
            new CommandParameter("$family", familyId),
            new CommandParameter("$now", now),
            new CommandParameter("$ip", address));

    /// <summary>
    /// Revokes the families that are not revoked yet, all of them or <paramref name="familyId"/> only
    /// </summary>
    /// <param name="familyId">The family to revoke; <see langword="null"/> for all</param>
    /// <param name="now">The time of the revocation</param>
    /// <returns>The ids of the families revoked</returns>
    public async Task<List<string>> RevokeAsync(string? familyId, long now)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand command = Command(
            connection,
            null,
            "UPDATE remote_devices SET revoked_at = $now WHERE revoked_at IS NULL AND ($family IS NULL OR family_key = $family) RETURNING family_key",
            new CommandParameter("$now", now),
            new CommandParameter("$family", familyId));
        List<string> revoked = new List<string>();
        await using SqliteDataReader rows = await command.ExecuteReaderAsync();
        while (await rows.ReadAsync())
            revoked.Add(rows.GetString(0));
        return revoked;
    }

    /// <summary>
    /// The devices whose family is not revoked and was used after <paramref name="usedAfter"/>, the last used first
    /// </summary>
    /// <param name="usedAfter">The oldest last use that counts</param>
    /// <returns>The devices</returns>
    public async Task<List<RemoteDevice>> DevicesAsync(long usedAfter)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand command = Command(
            connection,
            null,
            @"SELECT family_key, device_name, created_at, last_used_at, last_ip FROM remote_devices
            WHERE revoked_at IS NULL AND last_used_at > $after ORDER BY last_used_at DESC",
            new CommandParameter("$after", usedAfter));
        List<RemoteDevice> devices = new List<RemoteDevice>();
        await using SqliteDataReader rows = await command.ExecuteReaderAsync();
        while (await rows.ReadAsync())
        {
            devices.Add(new RemoteDevice(
                rows.GetString(0),
                rows.GetString(1),
                DateTimeOffset.FromUnixTimeSeconds(rows.GetInt64(2)),
                DateTimeOffset.FromUnixTimeSeconds(rows.GetInt64(3)),
                rows.IsDBNull(4) ? null : rows.GetString(4)));
        }
        return devices;
    }

    /// <summary>
    /// Deletes the families not used since <paramref name="usedBefore"/>: their tokens expired, and a revoked family
    /// is no longer used
    /// </summary>
    /// <param name="usedBefore">The last use before which a family goes</param>
    public async Task PruneAsync(long usedBefore) =>
        await this.ExecuteAsync("DELETE FROM remote_devices WHERE last_used_at <= $before", CancellationToken.None, new CommandParameter("$before", usedBefore));

    #endregion
}

/// <summary>
/// A family of refresh tokens as the store keeps it
/// </summary>
/// <param name="LastUsedAt">When the device last used its session or its token</param>
/// <param name="CurrentHash">The hash of the token in force</param>
/// <param name="PreviousHash">The hash of the token it replaced, or <see langword="null"/></param>
/// <param name="PreviousValidUntil">Until when the token replaced is still taken, or <see langword="null"/></param>
/// <param name="RevokedAt">When the family was revoked, or <see langword="null"/></param>
public sealed record TokenFamily(
    long LastUsedAt, string CurrentHash, string? PreviousHash, long? PreviousValidUntil, long? RevokedAt);
