// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;

namespace LuxDsp.Control;

/// <summary>
/// What was read of a library and holds until the library changes: the lists the server gives only whole and the counts
/// it does not tell
/// </summary>
public sealed class LibraryMemory
{
    #region Constants

    /// <summary>
    /// The most values kept, past which all of them are forgotten: each search keeps its count
    /// </summary>
    private const int MaxValues = 256;

    #endregion

    #region Fields

    /// <summary>
    /// The values, by what they are; a new dictionary once the library changed, so that a value being read is not kept
    /// </summary>
    private volatile ConcurrentDictionary<string, object> _values = new ConcurrentDictionary<string, object>();

    #endregion

    #region Public methods

    /// <summary>
    /// A value, read the first time
    /// </summary>
    /// <typeparam name="T">The value</typeparam>
    /// <param name="key">What the value is</param>
    /// <param name="read">Reads it</param>
    /// <returns>The value</returns>
    public async Task<T> GetAsync<T>(string key, Func<Task<T>> read) where T : notnull
    {
        ConcurrentDictionary<string, object> values = this._values;
        if (values.TryGetValue(key, out object? known))
            return (T)known;

        T value = await read();
        if (values.Count >= MaxValues)
            values.Clear();
        values[key] = value;
        return value;
    }

    /// <summary>
    /// Forgets everything, as the library changed
    /// </summary>
    public void Forget() => this._values = new ConcurrentDictionary<string, object>();

    #endregion
}
