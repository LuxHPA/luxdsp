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
    #region Constants

    /// <summary>
    /// The table of the music libraries
    /// </summary>
    private const string Libraries = "source_libraries";

    #endregion

    #region Static fields

    /// <summary>
    /// The columns of a music library
    /// </summary>
    private static readonly string[] s_libraryColumns = ["library_key", "name"];

    #endregion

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
        IReadOnlyList<MusicFolder> folders = await ReadListAsync(
            connection,
            transaction,
            settingsId,
            Libraries,
            s_libraryColumns,
            row => new MusicFolder(row.GetString(0), row.GetString(1)));
        return await this.ReadRowAsync(
            connection,
            transaction,
            settingsId,
            string.Join(", ", this.Columns),
            row =>
            {
                int address = this.AccessColumns.Count;
                return this.Read(
                    new Uri(row.GetString(address)),
                    row.IsDBNull(address + 1) ? null : row.GetString(address + 1),
                    row,
                    folders);
            });
    }

    /// <inheritdoc/>
    public override async Task WriteAsync(
        SqliteConnection connection, SqliteTransaction transaction, long settingsId, SourceSettings settings)
    {
        TSettings source = (TSettings)settings;
        await InsertAsync(
            connection,
            transaction,
            settingsId,
            this.Table,
            this.Columns,
            [.. this.AccessValues(source), source.Address.OriginalString, source.AcceptedCertificate]);
        foreach (MusicFolder folder in source.MusicFolders)
        {
            await InsertAsync(
                connection, transaction, settingsId, Libraries, s_libraryColumns, [folder.Id, folder.Name]);
        }
    }

    /// <inheritdoc/>
    public override TransportSettings? TransportOf(SourceSettings settings) => null;

    /// <inheritdoc/>
    public override async Task DeleteAsync(SqliteConnection connection, SqliteTransaction transaction, long settingsId)
    {
        await base.DeleteAsync(connection, transaction, settingsId);
        await DeleteAsync(connection, transaction, settingsId, Libraries);
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// The settings of a row
    /// </summary>
    /// <param name="address">The address of the server</param>
    /// <param name="acceptedCertificate">The certificate accepted for it; <see langword="null"/> for none</param>
    /// <param name="row">The row, which begins with the <see cref="AccessColumns"/> in their order</param>
    /// <param name="folders">The music libraries of the source</param>
    /// <returns>The settings</returns>
    protected abstract TSettings Read(
        Uri address, string? acceptedCertificate, SqliteDataReader row, IReadOnlyList<MusicFolder> folders);

    /// <summary>
    /// The values of the access to the server in a row
    /// </summary>
    /// <param name="settings">The settings</param>
    /// <returns>The values of the <see cref="AccessColumns"/>, in their order</returns>
    protected abstract IReadOnlyList<object?> AccessValues(TSettings settings);

    /// <summary>
    /// Reads a list of the source of the row <paramref name="settingsId"/> of <c>runtime_settings</c>
    /// </summary>
    /// <typeparam name="T">What a row holds</typeparam>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the read, if any</param>
    /// <param name="settingsId">The id of the row of <c>runtime_settings</c></param>
    /// <param name="table">The table of the list</param>
    /// <param name="columns">The columns to read</param>
    /// <param name="read">Reads them, in their order</param>
    /// <returns>The list, in the order it was written</returns>
    protected static async Task<IReadOnlyList<T>> ReadListAsync<T>(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        long settingsId,
        string table,
        IReadOnlyList<string> columns,
        Func<SqliteDataReader, T> read)
    {
        List<T> items = new List<T>();
        await using SqliteCommand command = Command(
            connection,
            transaction,
            $"SELECT {string.Join(", ", columns)} FROM {table} WHERE settings_id = $settings ORDER BY id",
            new CommandParameter("$settings", settingsId));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            items.Add(read(reader));
        return items;
    }

    /// <summary>
    /// Writes a row for the row <paramref name="settingsId"/> of <c>runtime_settings</c>
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the write</param>
    /// <param name="settingsId">The id of the row of <c>runtime_settings</c></param>
    /// <param name="table">The table</param>
    /// <param name="columns">The columns, without the row of <c>runtime_settings</c></param>
    /// <param name="values">Their values, in their order</param>
    protected static async Task InsertAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        long settingsId,
        string table,
        IReadOnlyList<string> columns,
        IReadOnlyList<object?> values)
    {
        await using SqliteCommand command = Command(
            connection,
            transaction,
            $@"INSERT INTO {table} (settings_id, {string.Join(", ", columns)})
            VALUES ($settings_id, {string.Join(", ", columns.Select(column => $"${column}"))})",
            [
                new CommandParameter("$settings_id", settingsId),
                .. columns.Zip(values, (column, value) => new CommandParameter($"${column}", value)),
            ]);
        await command.ExecuteNonQueryAsync();
    }

    #endregion

    #region Properties

    /// <summary>
    /// The columns of the table that hold what its kind of server is entered with
    /// </summary>
    protected abstract IReadOnlyList<string> AccessColumns { get; }

    /// <summary>
    /// The columns of the table that hold the settings, without the row of <c>runtime_settings</c>
    /// </summary>
    private IReadOnlyList<string> Columns => [.. this.AccessColumns, "address", "accepted_certificate"];

    #endregion
}
