// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Microsoft.Data.Sqlite;
using LuxDsp.Sources;
using LuxDsp.Sources.OpenSubsonic;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The settings of an OpenSubsonic source, in the <c>opensubsonic_sources</c> table, with its music libraries, when
/// only some of them show, in <c>opensubsonic_source_libraries</c>
/// </summary>
public sealed class OpenSubsonicSourceSettingsRecords : SourceSettingsRecords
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
        long id;
        OpenSubsonicSourceSettings source;
        await using (SqliteCommand command = Command(
            connection,
            transaction,
            @"SELECT id, address, username, password, accepted_certificate
            FROM opensubsonic_sources WHERE settings_id = $settings",
            new CommandParameter("$settings", settingsId)))
        await using (SqliteDataReader reader = await command.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync())
                throw new InvalidOperationException("the OpenSubsonic source has no row in opensubsonic_sources");
            id = reader.GetInt64(0);
            source = new OpenSubsonicSourceSettings(
                new Uri(reader.GetString(1)),
                new Credentials(reader.GetString(2), reader.GetString(3)),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                []);
        }

        List<MusicFolder> folders = new List<MusicFolder>();
        await using SqliteCommand select = Command(
            connection,
            transaction,
            "SELECT library_key, name FROM opensubsonic_source_libraries WHERE source_id = $source ORDER BY id",
            new CommandParameter("$source", id));
        await using SqliteDataReader libraries = await select.ExecuteReaderAsync();
        while (await libraries.ReadAsync())
            folders.Add(new MusicFolder(libraries.GetString(0), libraries.GetString(1)));
        return source with { MusicFolders = folders };
    }

    /// <inheritdoc/>
    public override TransportSettings? TransportOf(SourceSettings settings) => null;

    /// <inheritdoc/>
    public override async Task WriteAsync(
        SqliteConnection connection, SqliteTransaction transaction, long settingsId, SourceSettings settings)
    {
        OpenSubsonicSourceSettings source = (OpenSubsonicSourceSettings)settings;
        await using SqliteCommand insert = Command(
            connection,
            transaction,
            @"INSERT INTO opensubsonic_sources (settings_id, address, username, password, accepted_certificate)
            VALUES ($settings, $address, $username, $password, $certificate) RETURNING id",
            new CommandParameter("$settings", settingsId),
            new CommandParameter("$address", source.Address.OriginalString),
            new CommandParameter("$username", source.Credentials.Username),
            new CommandParameter("$password", source.Credentials.Password),
            new CommandParameter("$certificate", source.AcceptedCertificate));
        long id = (long)(await insert.ExecuteScalarAsync())!;
        foreach (MusicFolder folder in source.MusicFolders)
        {
            await using SqliteCommand library = Command(
                connection,
                transaction,
                "INSERT INTO opensubsonic_source_libraries (source_id, library_key, name) " +
                "VALUES ($source, $key, $name)",
                new CommandParameter("$source", id),
                new CommandParameter("$key", folder.Id),
                new CommandParameter("$name", folder.Name));
            await library.ExecuteNonQueryAsync();
        }
    }

    /// <inheritdoc/>
    public override async Task DeleteAsync(SqliteConnection connection, SqliteTransaction transaction, long settingsId)
    {
        await using SqliteCommand command = Command(
            connection,
            transaction,
            "DELETE FROM opensubsonic_sources WHERE settings_id = $settings",
            new CommandParameter("$settings", settingsId));
        await command.ExecuteNonQueryAsync();
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => OpenSubsonicSourceProvider.SourceKind;

    #endregion
}
