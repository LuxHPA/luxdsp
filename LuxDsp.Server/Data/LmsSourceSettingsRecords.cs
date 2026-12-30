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
        if (transport is null)
            throw new InvalidOperationException("the LMS source has no transport");
        return await this.ReadRowAsync(
            connection,
            transaction,
            settingsId,
            "host, control_port, username, password",
            row =>
            {
                LmsControlSettings? control = null;
                if (!row.IsDBNull(1))
                {
                    Credentials? credentials =
                        row.IsDBNull(2) ? null : new Credentials(row.GetString(2), row.GetString(3));
                    control = new LmsControlSettings(checked((ushort)row.GetInt64(1)), credentials);
                }
                return new LmsSourceSettings(row.GetString(0), transport, control);
            });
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

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => LmsSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override string Table => "lms_sources";

    #endregion
}
