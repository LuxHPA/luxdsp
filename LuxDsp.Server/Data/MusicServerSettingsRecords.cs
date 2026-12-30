// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Control;
using LuxDsp.Sources;
using LuxDsp.Sources.Queue;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The settings of a music server LuxDSP plays the files of, without a transport: its music libraries, when only some
/// of them show, are in <c>source_libraries</c>
/// </summary>
/// <typeparam name="TSettings">The settings of the source</typeparam>
public abstract class MusicServerSettingsRecords<TSettings> : SourceSettingsRecords
    where TSettings : MusicServerSettings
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
    public override async Task<SourceSettings> ReadAsync(
        SqliteConnection connection, SqliteTransaction? transaction, long settingsId, TransportSettings? transport)
    {
        IReadOnlyList<MusicFolder> folders = await ReadLibrariesAsync(connection, transaction, settingsId);
        return await this.ReadRowAsync(
            connection, transaction, settingsId, string.Join(", ", this.Columns), row => this.Read(row, folders));
    }

    /// <inheritdoc/>
    public override async Task WriteAsync(
        SqliteConnection connection, SqliteTransaction transaction, long settingsId, SourceSettings settings)
    {
        TSettings source = (TSettings)settings;
        await using SqliteCommand command = Command(
            connection,
            transaction,
            $@"INSERT INTO {this.Table} (settings_id, {string.Join(", ", this.Columns)})
            VALUES ($settings_id, {string.Join(", ", this.Columns.Select(column => $"${column}"))})",
            [
                new CommandParameter("$settings_id", settingsId),
                .. this.Columns.Zip(this.Values(source), (column, value) => new CommandParameter($"${column}", value)),
            ]);
        await command.ExecuteNonQueryAsync();
        await WriteLibrariesAsync(connection, transaction, settingsId, source.MusicFolders);
    }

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
    /// The settings of a row
    /// </summary>
    /// <param name="row">The row, with the <see cref="Columns"/> in their order</param>
    /// <param name="folders">The music libraries of the source</param>
    /// <returns>The settings</returns>
    protected abstract TSettings Read(SqliteDataReader row, IReadOnlyList<MusicFolder> folders);

    /// <summary>
    /// The values of a row
    /// </summary>
    /// <param name="settings">The settings</param>
    /// <returns>The values of the <see cref="Columns"/>, in their order</returns>
    protected abstract IReadOnlyList<object?> Values(TSettings settings);

    #endregion

    #region Private methods

    /// <summary>
    /// The music libraries of the source of the row <paramref name="settingsId"/> of <c>runtime_settings</c>
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the read, if any</param>
    /// <param name="settingsId">The id of the row of <c>runtime_settings</c></param>
    /// <returns>The libraries, in the order they were written</returns>
    private static async Task<IReadOnlyList<MusicFolder>> ReadLibrariesAsync(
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
    private static async Task WriteLibrariesAsync(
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

    #region Properties

    /// <summary>
    /// The columns of the table that hold the settings, without the row of <c>runtime_settings</c>
    /// </summary>
    protected abstract IReadOnlyList<string> Columns { get; }

    #endregion
}
