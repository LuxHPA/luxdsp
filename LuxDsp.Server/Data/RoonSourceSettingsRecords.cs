// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Sources;
using LuxDsp.Sources.Roon;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The settings of a Roon source, in the <c>roon_sources</c> table: the host and the control, whose Roon profile is
/// <see langword="null"/> without a control
/// </summary>
public sealed class RoonSourceSettingsRecords : SourceSettingsRecords
{
    #region Constructor

    /// <summary>
    /// Creates the records
    /// </summary>
    /// <param name="database">The database</param>
    public RoonSourceSettingsRecords(SqliteDatabase database)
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
            "SELECT host, roon_profile_key FROM roon_sources WHERE settings_id = $settings",
            new CommandParameter("$settings", settingsId));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            throw new InvalidOperationException("the Roon source has no row in roon_sources");
        if (transport is null)
            throw new InvalidOperationException("the Roon source has no transport");
        return new RoonSourceSettings(reader.GetString(0), transport, reader.IsDBNull(1) ? null : new RoonControlSettings(reader.GetString(1)));
    }

    /// <inheritdoc/>
    public override TransportSettings TransportOf(SourceSettings settings) => ((RoonSourceSettings)settings).Transport;

    /// <inheritdoc/>
    public override async Task WriteAsync(SqliteConnection connection, SqliteTransaction transaction, long settingsId, SourceSettings settings)
    {
        RoonSourceSettings roon = (RoonSourceSettings)settings;
        await using SqliteCommand command = Command(
            connection,
            transaction,
            "INSERT INTO roon_sources (settings_id, host, roon_profile_key) VALUES ($settings, $host, $profile)",
            new CommandParameter("$settings", settingsId),
            new CommandParameter("$host", roon.Host),
            new CommandParameter("$profile", roon.Control?.ProfileId));
        await command.ExecuteNonQueryAsync();
    }

    /// <inheritdoc/>
    public override async Task DeleteAsync(SqliteConnection connection, SqliteTransaction transaction, long settingsId)
    {
        await using SqliteCommand command = Command(connection, transaction, "DELETE FROM roon_sources WHERE settings_id = $settings", new CommandParameter("$settings", settingsId));
        await command.ExecuteNonQueryAsync();
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => RoonSourceProvider.SourceKind;

    #endregion
}
