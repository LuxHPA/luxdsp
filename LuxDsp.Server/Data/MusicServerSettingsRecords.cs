// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Control;
using LuxDsp.Sources;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The settings of a music server LuxDSP plays the files of, without a transport: its music libraries, when only some
/// of them show, are in <c>source_libraries</c>
/// </summary>
public abstract class MusicServerSettingsRecords : SourceSettingsRecords
{
    #region Constructor

    /// <summary>
    /// Creates the records
    /// </summary>
    /// <param name="database">The database</param>
    protected MusicServerSettingsRecords(SqliteDatabase database)
        : base(database)
    {
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override TransportSettings? TransportOf(SourceSettings settings) => null;

    /// <inheritdoc/>
    public override async Task DeleteAsync(SqliteConnection connection, SqliteTransaction transaction, long settingsId)
    {
        await base.DeleteAsync(connection, transaction, settingsId);
        await using SqliteCommand command = Command(
            connection,
            transaction,
            "DELETE FROM source_libraries WHERE settings_id = $settings",
            new CommandParameter("$settings", settingsId));
        await command.ExecuteNonQueryAsync();
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// The music libraries of the source of the row <paramref name="settingsId"/> of <c>runtime_settings</c>
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the read, if any</param>
    /// <param name="settingsId">The id of the row of <c>runtime_settings</c></param>
    /// <returns>The libraries, in the order they were written</returns>
    protected static async Task<IReadOnlyList<MusicFolder>> ReadLibrariesAsync(
        SqliteConnection connection, SqliteTransaction? transaction, long settingsId)
    {
        List<MusicFolder> folders = new List<MusicFolder>();
        await using SqliteCommand command = Command(
            connection,
            transaction,
            "SELECT library_key, name FROM source_libraries WHERE settings_id = $settings ORDER BY id",
            new CommandParameter("$settings", settingsId));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            folders.Add(new MusicFolder(reader.GetString(0), reader.GetString(1)));
        return folders;
    }

    /// <summary>
    /// Writes the music libraries of the source of the row <paramref name="settingsId"/> of <c>runtime_settings</c>
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the write</param>
    /// <param name="settingsId">The id of the row of <c>runtime_settings</c></param>
    /// <param name="folders">The libraries</param>
    protected static async Task WriteLibrariesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long settingsId,
        IReadOnlyList<MusicFolder> folders)
    {
        foreach (MusicFolder folder in folders)
        {
            await using SqliteCommand command = Command(
                connection,
                transaction,
                "INSERT INTO source_libraries (settings_id, library_key, name) VALUES ($settings, $key, $name)",
                new CommandParameter("$settings", settingsId),
                new CommandParameter("$key", folder.Id),
                new CommandParameter("$name", folder.Name));
            await command.ExecuteNonQueryAsync();
        }
    }

    #endregion
}
