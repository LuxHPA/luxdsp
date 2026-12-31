// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Sources;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The table of one kind of source, whose row holds the settings of the source of the instance; the transport is in
/// <c>runtime_settings</c>, which <see cref="Settings.SettingsStore"/> reads and writes
/// </summary>
public abstract class SourceSettingsRecords : SqliteStore
{
    #region Constructor

    /// <summary>
    /// Creates the records
    /// </summary>
    /// <param name="database">The database</param>
    protected SourceSettingsRecords(SqliteDatabase database)
        : base(database)
    {
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The settings of the source of the row <paramref name="settingsId"/> of <c>runtime_settings</c>
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the read, if any</param>
    /// <param name="settingsId">The id of the row of <c>runtime_settings</c></param>
    /// <param name="transport">The transport of the source, or <see langword="null"/> for a source without one</param>
    /// <returns>The settings</returns>
    /// <exception cref="InvalidOperationException">
    /// The table has no row for <paramref name="settingsId"/>, or the source lacks the transport it needs
    /// </exception>
    public abstract Task<SourceSettings> ReadAsync(
        SqliteConnection connection, SqliteTransaction? transaction, long settingsId, TransportSettings? transport);

    /// <summary>
    /// The transport of <paramref name="settings"/>
    /// </summary>
    /// <param name="settings">The settings, of the kind of the records</param>
    /// <returns>The transport, or <see langword="null"/> for a source without one</returns>
    public abstract TransportSettings? TransportOf(SourceSettings settings);

    /// <summary>
    /// Writes the row of <paramref name="settings"/> for the row <paramref name="settingsId"/> of <c>runtime_settings</c>
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the write</param>
    /// <param name="settingsId">The id of the row of <c>runtime_settings</c></param>
    /// <param name="settings">The settings, of the kind of the records</param>
    public abstract Task WriteAsync(SqliteConnection connection, SqliteTransaction transaction, long settingsId, SourceSettings settings);

    /// <summary>
    /// Deletes what the source keeps of the row <paramref name="settingsId"/> of <c>runtime_settings</c>, if any
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the write</param>
    /// <param name="settingsId">The id of the row of <c>runtime_settings</c></param>
    public virtual Task DeleteAsync(SqliteConnection connection, SqliteTransaction transaction, long settingsId) =>
        DeleteAsync(connection, transaction, settingsId, this.Table);

    #endregion

    #region Protected methods

    /// <summary>
    /// Deletes what a table keeps of the row <paramref name="settingsId"/> of <c>runtime_settings</c>, if any
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the write</param>
    /// <param name="settingsId">The id of the row of <c>runtime_settings</c></param>
    /// <param name="table">The table</param>
    protected static async Task DeleteAsync(
        SqliteConnection connection, SqliteTransaction transaction, long settingsId, string table)
    {
        await using SqliteCommand command = Command(
            connection,
            transaction,
            $"DELETE FROM {table} WHERE settings_id = $settings",
            new CommandParameter("$settings", settingsId));
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Reads the row of the row <paramref name="settingsId"/> of <c>runtime_settings</c>
    /// </summary>
    /// <typeparam name="T">What the row holds</typeparam>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the read, if any</param>
    /// <param name="settingsId">The id of the row of <c>runtime_settings</c></param>
    /// <param name="columns">The columns to read, separated by commas</param>
    /// <param name="read">Reads them, in their order</param>
    /// <returns>What the row holds</returns>
    /// <exception cref="InvalidOperationException">
    /// The table has no row for <paramref name="settingsId"/>
    /// </exception>
    protected async Task<T> ReadRowAsync<T>(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        long settingsId,
        string columns,
        Func<SqliteDataReader, T> read)
    {
        await using SqliteCommand command = Command(
            connection,
            transaction,
            $"SELECT {columns} FROM {this.Table} WHERE settings_id = $settings",
            new CommandParameter("$settings", settingsId));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
            throw new InvalidOperationException($"the source {this.Kind} has no row in {this.Table}");
        return read(reader);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The kind of the source, the <c>name</c> of its row of <c>source_kinds</c>
    /// </summary>
    public abstract string Kind { get; }

    /// <summary>
    /// The name of the table
    /// </summary>
    protected abstract string Table { get; }

    #endregion
}
