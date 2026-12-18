// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxHPA.Common.Database;

namespace LuxHPA.Common.BaseModels;

/// <summary>
/// The base of every class that reads or writes tables of a <see cref="SqliteDatabase"/>: connections, commands with
/// <c>$name</c> parameters, and the values of the domain tables
/// </summary>
public abstract class SqliteStore
{
    #region Constructor

    /// <summary>
    /// Creates the store of <paramref name="database"/>
    /// </summary>
    /// <param name="database">The database that holds the tables</param>
    protected SqliteStore(SqliteDatabase database)
    {
        this.Database = database;
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// An open connection, with foreign keys enforced
    /// </summary>
    /// <returns>The connection</returns>
    protected Task<SqliteConnection> OpenAsync() => this.Database.OpenAsync();

    /// <summary>
    /// A command of <paramref name="connection"/> in <paramref name="transaction"/>, with the <c>$name</c>
    /// parameters of <paramref name="parameters"/>; a <see langword="null"/> value is SQL <c>NULL</c>
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction, or <see langword="null"/></param>
    /// <param name="text">The SQL</param>
    /// <param name="parameters">The parameters</param>
    /// <returns>The command</returns>
    protected static SqliteCommand Command(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string text,
        params ReadOnlySpan<CommandParameter> parameters)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = text;
        foreach (CommandParameter parameter in parameters)
            command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
        return command;
    }

    /// <summary>
    /// Runs one command on a connection of its own, without a transaction
    /// </summary>
    /// <param name="text">The SQL</param>
    /// <param name="cancellation">Cancels the command</param>
    /// <param name="parameters">The parameters</param>
    /// <returns>The rows changed</returns>
    /// <exception cref="SqliteException">The database failed</exception>
    protected async Task<int> ExecuteAsync(string text, CancellationToken cancellation, params CommandParameter[] parameters)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand command = Command(connection, null, text, parameters);
        return await command.ExecuteNonQueryAsync(cancellation);
    }

    /// <summary>
    /// Runs one query on a connection of its own, without a transaction
    /// </summary>
    /// <param name="text">The SQL</param>
    /// <param name="cancellation">Cancels the query</param>
    /// <param name="parameters">The parameters</param>
    /// <returns>
    /// The first column of the first row: <see cref="DBNull.Value"/> for SQL <c>NULL</c>, <see langword="null"/>
    /// without rows
    /// </returns>
    /// <exception cref="SqliteException">The database failed</exception>
    protected async Task<object?> ScalarAsync(string text, CancellationToken cancellation, params CommandParameter[] parameters)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand command = Command(connection, null, text, parameters);
        return await command.ExecuteScalarAsync(cancellation);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The database that holds the tables
    /// </summary>
    protected SqliteDatabase Database { get; }

    /// <summary>
    /// The values of the domain tables of the database
    /// </summary>
    protected DomainValues Domains => this.Database.Domains;

    #endregion
}
