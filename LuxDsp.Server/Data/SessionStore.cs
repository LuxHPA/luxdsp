// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The open sessions, keyed by the SHA-256 of their cookie token. Every change rewrites the <c>admin_sessions</c>
/// table, so that the sessions outlive a restart
/// </summary>
public sealed class SessionStore : SqliteStore
{
    #region Constructor

    /// <summary>
    /// Creates the store of <paramref name="sessions"/>
    /// </summary>
    /// <param name="database">The database that holds the sessions</param>
    /// <param name="sessions">The sessions by the hash of their token</param>
    private SessionStore(SqliteDatabase database, Dictionary<string, Session> sessions)
        : base(database)
    {
        this.Sessions = sessions;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the saved sessions: the local ones and the remote ones whose family is not revoked
    /// </summary>
    /// <param name="database">The database that holds the sessions</param>
    /// <returns>The sessions</returns>
    public static async Task<SessionStore> LoadAsync(SqliteDatabase database)
    {
        Dictionary<string, Session> sessions = new Dictionary<string, Session>();
        await using SqliteConnection connection = await database.OpenAsync();
        await using SqliteCommand command = Command(
            connection,
            null,
            @"SELECT token_hash, csrf_token, expires_at, session_kind_id,
                (SELECT family_key FROM remote_devices WHERE id = remote_device_id)
            FROM admin_sessions
            WHERE remote_device_id IS NULL OR remote_device_id IN (SELECT id FROM remote_devices WHERE revoked_at IS NULL)");
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            sessions[reader.GetString(0)] = new Session(
                reader.GetString(1),
                (ulong)reader.GetInt64(2),
                database.Domains.Value<SessionKind>(ServerSchema.SessionKinds, reader.GetInt64(3)),
                reader.IsDBNull(4) ? null : reader.GetString(4));
        }
        return new SessionStore(database, sessions);
    }

    /// <summary>
    /// Drops the expired sessions, except those an open connection holds
    /// </summary>
    /// <param name="held">The hashes of the sessions an open connection holds</param>
    /// <returns>Whether any session expired</returns>
    public bool Prune(IReadOnlySet<string> held)
    {
        ulong now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        List<string> expired = this.Sessions.Where(pair => pair.Value.ExpiresAt <= now && !held.Contains(pair.Key)).Select(pair => pair.Key).ToList();
        foreach (string token in expired)
            this.Sessions.Remove(token);
        return expired.Count > 0;
    }

    /// <summary>
    /// Rewrites the <c>admin_sessions</c> table with the sessions in one transaction; a remote session whose family is
    /// gone is left out. The caller holds the store until the write ends, so writes never overlap. A failure leaves
    /// the sessions in memory only
    /// </summary>
    /// <param name="logger">The log of the write that fails</param>
    public async Task SaveAsync(ILogger logger)
    {
        try
        {
            await using SqliteConnection connection = await this.OpenAsync();
            await using SqliteTransaction transaction = connection.BeginTransaction();
            await using (SqliteCommand delete = Command(connection, transaction, "DELETE FROM admin_sessions"))
                await delete.ExecuteNonQueryAsync();
            foreach ((string hash, Session session) in this.Sessions)
            {
                await using SqliteCommand insert = Command(
                    connection,
                    transaction,
                    @"INSERT INTO admin_sessions (token_hash, csrf_token, expires_at, session_kind_id, remote_device_id)
                    SELECT $hash, $csrf, $expires, $kind, (SELECT id FROM remote_devices WHERE family_key = $family)
                    WHERE $family IS NULL OR EXISTS (SELECT 1 FROM remote_devices WHERE family_key = $family)",
                    new CommandParameter("$hash", hash),
                    new CommandParameter("$csrf", session.CsrfToken),
                    new CommandParameter("$expires", (long)session.ExpiresAt),
                    new CommandParameter("$kind", this.Domains.Id(ServerSchema.SessionKinds, session.Kind)),
                    new CommandParameter("$family", session.FamilyId));
                await insert.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync();
        }
        catch (SqliteException error)
        {
            logger.LogWarning("the sessions could not be saved error={Error}", error.Message);
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// The sessions by the hash of their token
    /// </summary>
    public Dictionary<string, Session> Sessions { get; }

    #endregion
}

/// <summary>
/// A session: its CSRF token, when it expires, in Unix seconds, and its kind; a remote session also belongs to the
/// family of the refresh token it was opened with
/// </summary>
/// <param name="CsrfToken">The CSRF token of the session</param>
/// <param name="ExpiresAt">When the session expires, in Unix seconds</param>
/// <param name="Kind">The kind of the session</param>
/// <param name="FamilyId">The family of the refresh token of a remote session; <see langword="null"/> for a local one</param>
public sealed record Session(string CsrfToken, ulong ExpiresAt, SessionKind Kind, string? FamilyId);

/// <summary>
/// The kind of a session
/// </summary>
public enum SessionKind
{
    /// <summary>
    /// Opened by a direct request without a password; it counts for direct requests only
    /// </summary>
    Local,

    /// <summary>
    /// Opened through the proxy with the password and the second factor, or with a refresh; it lasts a short time,
    /// renewed at every use
    /// </summary>
    Remote,
}
