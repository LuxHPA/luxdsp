// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Sources;
using LuxDsp.Sources.OpenSubsonic;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The settings of an OpenSubsonic source, in the <c>opensubsonic_sources</c> table
/// </summary>
public sealed class OpenSubsonicSourceSettingsRecords : MusicServerSettingsRecords
{
    #region Constructor

    /// <summary>
    /// Creates the records
    /// </summary>
    /// <param name="database">The database</param>
    public OpenSubsonicSourceSettingsRecords(SqliteDatabase database)
        : base(database)
    {
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override async Task<SourceSettings> ReadAsync(
        SqliteConnection connection, SqliteTransaction? transaction, long settingsId, TransportSettings? transport)
    {
        OpenSubsonicSourceSettings source = await this.ReadRowAsync(
            connection,
            transaction,
            settingsId,
            "address, username, password, accepted_certificate",
            row => new OpenSubsonicSourceSettings(
                new Uri(row.GetString(0)),
                new Credentials(row.GetString(1), row.GetString(2)),
                row.IsDBNull(3) ? null : row.GetString(3),
                []));
        return source with { MusicFolders = await ReadLibrariesAsync(connection, transaction, settingsId) };
    }

    /// <inheritdoc/>
    public override async Task WriteAsync(
        SqliteConnection connection, SqliteTransaction transaction, long settingsId, SourceSettings settings)
    {
        OpenSubsonicSourceSettings source = (OpenSubsonicSourceSettings)settings;
        await using SqliteCommand command = Command(
            connection,
            transaction,
            @"INSERT INTO opensubsonic_sources (settings_id, address, username, password, accepted_certificate)
            VALUES ($settings, $address, $username, $password, $certificate)",
            new CommandParameter("$settings", settingsId),
            new CommandParameter("$address", source.Address.OriginalString),
            new CommandParameter("$username", source.Credentials.Username),
            new CommandParameter("$password", source.Credentials.Password),
            new CommandParameter("$certificate", source.AcceptedCertificate));
        await command.ExecuteNonQueryAsync();
        await WriteLibrariesAsync(connection, transaction, settingsId, source.MusicFolders);
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => OpenSubsonicSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override string Table => "opensubsonic_sources";

    #endregion
}
