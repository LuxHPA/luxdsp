// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Sources;
using LuxDsp.Sources.Lms;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The settings of an LMS source, in the <c>lms_sources</c> table: the host and the control, whose port is
/// <see langword="null"/> without a control and whose credentials are both present or both absent
/// </summary>
public sealed class LmsSourceSettingsRecords : SourceSettingsRecords
{
    #region Constructor

    /// <summary>
    /// Creates the records
    /// </summary>
    /// <param name="database">The database</param>
    public LmsSourceSettingsRecords(SqliteDatabase database)
        : base(database)
    {
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override async Task<SourceSettings> ReadAsync(
        SqliteConnection connection, SqliteTransaction? transaction, long settingsId, TransportSettings? transport)
    {
        await using SqliteCommand command = Command(
            connection,
            transaction,
            "SELECT host, control_port, username, password FROM lms_sources WHERE settings_id = $settings",
            new CommandParameter("$settings", settingsId));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            throw new InvalidOperationException("the LMS source has no row in lms_sources");
        if (transport is null)
            throw new InvalidOperationException("the LMS source has no transport");
        LmsControlSettings? control = null;
        if (!reader.IsDBNull(1))
        {
            Credentials? credentials = reader.IsDBNull(2) ? null : new Credentials(reader.GetString(2), reader.GetString(3));
            control = new LmsControlSettings(checked((ushort)reader.GetInt64(1)), credentials);
        }
        return new LmsSourceSettings(reader.GetString(0), transport, control);
    }

    /// <inheritdoc/>
    public override TransportSettings TransportOf(SourceSettings settings) => ((LmsSourceSettings)settings).Transport;

    /// <inheritdoc/>
    public override async Task WriteAsync(SqliteConnection connection, SqliteTransaction transaction, long settingsId, SourceSettings settings)
    {
        LmsSourceSettings lms = (LmsSourceSettings)settings;
        await using SqliteCommand command = Command(
            connection,
            transaction,
            "INSERT INTO lms_sources (settings_id, host, control_port, username, password) VALUES ($settings, $host, $port, $username, $password)",
            new CommandParameter("$settings", settingsId),
            new CommandParameter("$host", lms.Host),
            new CommandParameter("$port", lms.Control is null ? null : (long)lms.Control.Port),
            new CommandParameter("$username", lms.Control?.Credentials?.Username),
            new CommandParameter("$password", lms.Control?.Credentials?.Password));
        await command.ExecuteNonQueryAsync();
    }

    /// <inheritdoc/>
    public override async Task DeleteAsync(SqliteConnection connection, SqliteTransaction transaction, long settingsId)
    {
        await using SqliteCommand command = Command(connection, transaction, "DELETE FROM lms_sources WHERE settings_id = $settings", new CommandParameter("$settings", settingsId));
        await command.ExecuteNonQueryAsync();
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => LmsSourceProvider.SourceKind;

    #endregion
}
