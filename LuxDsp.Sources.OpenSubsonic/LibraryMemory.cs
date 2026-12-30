// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Collections.Concurrent;

namespace LuxDsp.Sources.OpenSubsonic;

/// <summary>
/// What was read of a library and holds until the server scans its files again: the lists the server gives only whole
/// and the counts it does not tell
/// </summary>
internal sealed class LibraryMemory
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

    /// <summary>
    /// The state of the scan the values are of; <see langword="null"/> before the first one
    /// </summary>
    private SubsonicScanStatus? _scan;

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
    /// Whether the library changed since <see cref="Forget"/>: the server scans its files, or ended another scan
    /// </summary>
    /// <param name="status">The state of the scan</param>
    /// <returns>Whether the library changed</returns>
    public bool IsChanged(SubsonicScanStatus status) =>
        this._scan is null || status.Scanning || status.LastScan != this._scan.LastScan;

    /// <summary>
    /// Forgets everything
    /// </summary>
    /// <param name="status">The state of the scan from which the values are read again</param>
    public void Forget(SubsonicScanStatus status)
    {
        this._scan = status;
        this._values = new ConcurrentDictionary<string, object>();
    }

    #endregion
}
