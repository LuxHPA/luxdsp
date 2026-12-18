// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxHPA.Common.Converters;

namespace LuxHPA.Common.Database;

/// <summary>
/// The versioned schema of the tables of one module. The version applied is kept by <see cref="Name"/> in
/// <c>schema_versions</c>; every step after it runs in its own transaction, with foreign keys off so that a step may
/// rebuild a table that others refer to, and checked before its commit
/// </summary>
public abstract class DatabaseSchema
{
    #region Public methods

    /// <summary>
    /// Applies the steps after the version of <paramref name="database"/>, loads the domain tables into
    /// <see cref="SqliteDatabase.Domains"/> and creates the initial rows
    /// </summary>
    /// <param name="database">The database to apply the schema to</param>
    /// <exception cref="SqliteException">A statement failed; the database stays at the last step committed</exception>
    /// <exception cref="InvalidOperationException">
    /// A step broke a foreign key, or the rows of a domain table are not the names declared
    /// </exception>
    public async Task ApplyAsync(SqliteDatabase database)
    {
        await using SqliteConnection connection = await database.OpenAsync();
        await using (SqliteCommand create = connection.CreateCommand())
        {
            create.CommandText = @"CREATE TABLE IF NOT EXISTS schema_versions (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE,
                version INTEGER NOT NULL
            ) STRICT";
            await create.ExecuteNonQueryAsync();
        }

        long applied = 0;
        await using (SqliteCommand version = connection.CreateCommand())
        {
            version.CommandText = "SELECT version FROM schema_versions WHERE name = $name";
            version.Parameters.AddWithValue("$name", this.Name);
            if (await version.ExecuteScalarAsync() is long stored)
                applied = stored;
        }

        for (int step = (int)applied; step < this.Steps.Count; step++)
        {
            // The pragma has no effect inside a transaction; the pooled connection gets it back whatever happens
            await using (SqliteCommand off = connection.CreateCommand())
            {
                off.CommandText = "PRAGMA foreign_keys = OFF";
                await off.ExecuteNonQueryAsync();
            }
            try
            {
                await using SqliteTransaction transaction = connection.BeginTransaction();
                foreach (string statement in this.Steps[step].Statements)
                {
                    await using SqliteCommand command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = statement;
                    await command.ExecuteNonQueryAsync();
                }

                await using (SqliteCommand check = connection.CreateCommand())
                {
                    check.Transaction = transaction;
                    check.CommandText = "PRAGMA foreign_key_check";
                    await using SqliteDataReader violations = await check.ExecuteReaderAsync();
                    if (await violations.ReadAsync())
                        throw new InvalidOperationException($"step {step + 1} of schema {this.Name} breaks a foreign key of table {violations.GetString(0)}");
                }

                await using (SqliteCommand record = connection.CreateCommand())
                {
                    record.Transaction = transaction;
                    record.CommandText = "INSERT INTO schema_versions (name, version) VALUES ($name, $version) ON CONFLICT (name) DO UPDATE SET version = excluded.version";
                    record.Parameters.AddWithValue("$name", this.Name);
                    record.Parameters.AddWithValue("$version", step + 1);
                    await record.ExecuteNonQueryAsync();
                }
                await transaction.CommitAsync();
            }
            finally
            {
                await using SqliteCommand on = connection.CreateCommand();
                on.CommandText = "PRAGMA foreign_keys = ON";
                await on.ExecuteNonQueryAsync();
            }
        }

        foreach (DomainTable domain in this.Domains)
        {
            Dictionary<string, long> ids = new Dictionary<string, long>(StringComparer.Ordinal);
            await using (SqliteCommand read = connection.CreateCommand())
            {
                read.CommandText = $"SELECT id, name FROM {domain.Table}";
                await using SqliteDataReader rows = await read.ExecuteReaderAsync();
                while (await rows.ReadAsync())
                    ids[rows.GetString(1)] = rows.GetInt64(0);
            }
            if (!ids.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(domain.Names))
                throw new InvalidOperationException($"domain table {domain.Table} of schema {this.Name} has the rows {string.Join(", ", ids.Keys)}, not {string.Join(", ", domain.Names)}");
            database.Domains.Load(domain.Table, ids);
        }

        if (this.InitialRows.Count != 0)
        {
            await using SqliteTransaction transaction = connection.BeginTransaction();
            foreach (string statement in this.InitialRows)
            {
                await using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = statement;
                await command.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync();
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// The name the version of the schema is kept by
    /// </summary>
    protected abstract string Name { get; }

    /// <summary>
    /// The steps, in order: step <c>n</c> brings the schema to version <c>n</c>, counted from 1
    /// </summary>
    protected abstract IReadOnlyList<SchemaStep> Steps { get; }

    /// <summary>
    /// The domain tables of the module, with the names the code uses
    /// </summary>
    protected abstract IReadOnlyList<DomainTable> Domains { get; }

    /// <summary>
    /// The idempotent statements that create the rows that exist before any store reads them, run at every apply
    /// </summary>
    protected virtual IReadOnlyList<string> InitialRows => [];

    #endregion
}

/// <summary>
/// One version of a schema
/// </summary>
/// <param name="Statements">The statements that bring the schema from the version before to this one</param>
public sealed record SchemaStep(IReadOnlyList<string> Statements);

/// <summary>
/// A domain table: one row per value of a set, with the names the code uses
/// </summary>
/// <param name="Table">The table</param>
/// <param name="Names">The name of every row</param>
public sealed record DomainTable(string Table, IReadOnlyList<string> Names)
{
    #region Public methods

    /// <summary>
    /// The domain table of the members of <typeparamref name="T"/>, named as their JSON names
    /// </summary>
    /// <typeparam name="T">The enumeration</typeparam>
    /// <param name="table">The table</param>
    /// <returns>The domain table</returns>
    public static DomainTable Of<T>(string table)
        where T : struct, Enum =>
        new DomainTable(table, Enum.GetValues<T>().Select(SnakeCaseEnumConverter<T>.Name).ToList());

    #endregion
}
