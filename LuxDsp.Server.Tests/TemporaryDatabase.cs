// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Engine;
using LuxDsp.Server.Data;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The database file of a test, in a directory of its own that is deleted at the end
/// </summary>
internal sealed class TemporaryDatabase : IDisposable
{
    #region Fields

    /// <summary>
    /// The directory of the database
    /// </summary>
    private readonly string _directory = Directory.CreateTempSubdirectory("luxdsp-tests-").FullName;

    #endregion

    #region Public methods

    /// <summary>
    /// Opens the database as a start of the server does, with the schemas applied
    /// </summary>
    /// <returns>The database</returns>
    public async Task<SqliteDatabase> OpenAsync()
    {
        SqliteDatabase database = new SqliteDatabase(this.File);
        await new EngineSchema().ApplyAsync(database);
        await new ServerSchema().ApplyAsync(database);
        return database;
    }

    /// <summary>
    /// Closes the connections to the database and deletes its directory
    /// </summary>
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(this._directory, true);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The path of the database file
    /// </summary>
    public string File => Path.Combine(this._directory, "luxdsp.sqlite3");

    #endregion
}
