// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;

namespace LuxHPA.Common.Database;

/// <summary>
/// A SQLite database file, with foreign keys enforced on every connection and the values of the domain tables its
/// schemas load
/// </summary>
public sealed class SqliteDatabase
{
    #region Constants

    /// <summary>
    /// How long a connection waits for a lock held by another one, in seconds
    /// </summary>
    private const int BusyWaitSeconds = 5;

    #endregion

    #region Fields

    /// <summary>
    /// The connection string every connection opens with
    /// </summary>
    private readonly string _connectionString;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the database at <paramref name="path"/>
    /// </summary>
    /// <param name="path">The database file</param>
    public SqliteDatabase(string path)
    {
        this._connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            DefaultTimeout = BusyWaitSeconds,
            Pooling = true,
        }.ToString();
        this.Path = path;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// An open connection, with foreign keys enforced
    /// </summary>
    /// <returns>The connection</returns>
    public async Task<SqliteConnection> OpenAsync()
    {
        SqliteConnection connection = new SqliteConnection(this._connectionString);
        await connection.OpenAsync();
        return connection;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The database file
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// The values of the domain tables, loaded by the schemas when they are applied
    /// </summary>
    public DomainValues Domains { get; } = new DomainValues();

    #endregion
}
