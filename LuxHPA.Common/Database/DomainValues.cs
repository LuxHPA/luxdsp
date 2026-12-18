// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Common.Converters;

namespace LuxHPA.Common.Database;

/// <summary>
/// The rows of the domain tables, by table: the id of each name and the name of each id. The schemas load them once
/// their steps are applied, and they change only with a step
/// </summary>
public sealed class DomainValues
{
    #region Fields

    /// <summary>
    /// The id of each name, by table
    /// </summary>
    private readonly Dictionary<string, Dictionary<string, long>> _ids = new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal);

    /// <summary>
    /// The name of each id, by table
    /// </summary>
    private readonly Dictionary<string, Dictionary<long, string>> _names = new Dictionary<string, Dictionary<long, string>>(StringComparer.Ordinal);

    #endregion

    #region Public methods

    /// <summary>
    /// The id of the row <paramref name="name"/> of <paramref name="table"/>
    /// </summary>
    /// <param name="table">The domain table</param>
    /// <param name="name">The name of the row</param>
    /// <returns>The id of the row</returns>
    /// <exception cref="InvalidOperationException">The table is not loaded, or has no such row</exception>
    public long Id(string table, string name)
    {
        if (!this._ids.TryGetValue(table, out Dictionary<string, long>? ids))
            throw new InvalidOperationException($"domain table {table} is not loaded");
        if (!ids.TryGetValue(name, out long id))
            throw new InvalidOperationException($"domain table {table} has no row `{name}`");
        return id;
    }

    /// <summary>
    /// The name of the row <paramref name="id"/> of <paramref name="table"/>
    /// </summary>
    /// <param name="table">The domain table</param>
    /// <param name="id">The id of the row</param>
    /// <returns>The name of the row</returns>
    /// <exception cref="InvalidOperationException">The table is not loaded, or has no such row</exception>
    public string Name(string table, long id)
    {
        if (!this._names.TryGetValue(table, out Dictionary<long, string>? names))
            throw new InvalidOperationException($"domain table {table} is not loaded");
        if (!names.TryGetValue(id, out string? name))
            throw new InvalidOperationException($"domain table {table} has no row {id}");
        return name;
    }

    /// <summary>
    /// The id of the row of <paramref name="table"/> named as the JSON names <paramref name="value"/>
    /// </summary>
    /// <typeparam name="T">The enumeration</typeparam>
    /// <param name="table">The domain table</param>
    /// <param name="value">The member</param>
    /// <returns>The id of the row</returns>
    /// <exception cref="InvalidOperationException">The table is not loaded, or has no such row</exception>
    public long Id<T>(string table, T value)
        where T : struct, Enum =>
        this.Id(table, SnakeCaseEnumConverter<T>.Name(value));

    /// <summary>
    /// The member the row <paramref name="id"/> of <paramref name="table"/> names
    /// </summary>
    /// <typeparam name="T">The enumeration</typeparam>
    /// <param name="table">The domain table</param>
    /// <param name="id">The id of the row</param>
    /// <returns>The member</returns>
    /// <exception cref="InvalidOperationException">The table is not loaded, has no such row, or the name is no member</exception>
    public T Value<T>(string table, long id)
        where T : struct, Enum =>
        SnakeCaseEnumConverter<T>.Value(this.Name(table, id));

    #endregion

    #region Internal methods

    /// <summary>
    /// Replaces the rows of <paramref name="table"/>
    /// </summary>
    /// <param name="table">The domain table</param>
    /// <param name="ids">The id of each name</param>
    internal void Load(string table, Dictionary<string, long> ids)
    {
        this._ids[table] = ids;
        this._names[table] = ids.ToDictionary(pair => pair.Value, pair => pair.Key);
    }

    #endregion
}
