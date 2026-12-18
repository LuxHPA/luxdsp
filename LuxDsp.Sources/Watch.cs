// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources;

/// <summary>
/// A value that its readers follow: every publication bumps the version and wakes the waiters
/// </summary>
/// <typeparam name="T">The value</typeparam>
public sealed class Watch<T>
{
    #region Fields

    /// <summary>
    /// Guards the value, the version and the completion of the waiters
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The value last published
    /// </summary>
    private T _value;

    /// <summary>
    /// The number of publications
    /// </summary>
    private ulong _version;

    /// <summary>
    /// Completes at the next publication
    /// </summary>
    private TaskCompletionSource _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the watch at version 0
    /// </summary>
    /// <param name="initial">The value before the first publication, at version 0</param>
    public Watch(T initial)
    {
        this._value = initial;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Replaces the value and wakes the waiters
    /// </summary>
    /// <param name="value">The new value</param>
    public void Publish(T value)
    {
        TaskCompletionSource changed;

        lock (this._gate)
        {
            this._value = value;
            this._version++;
            changed = this._changed;
            this._changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        changed.SetResult();
    }

    /// <summary>
    /// A task that completes at the first publication after version <paramref name="seen"/>
    /// </summary>
    /// <param name="seen">The version the reader holds</param>
    /// <returns>The task, already complete when the version moved past <paramref name="seen"/></returns>
    public Task ChangedSince(ulong seen)
    {
        lock (this._gate)
        {
            return this._version != seen ? Task.CompletedTask : this._changed.Task;
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// The value and its version
    /// </summary>
    public WatchedValue<T> Current
    {
        get
        {
            lock (this._gate)
            {
                return new WatchedValue<T>(this._value, this._version);
            }
        }
    }

    #endregion
}

/// <summary>
/// A value of a <see cref="Watch{T}"/> with the version it was published at
/// </summary>
/// <typeparam name="T">The value</typeparam>
/// <param name="Value">The value</param>
/// <param name="Version">The number of publications up to the value</param>
public readonly record struct WatchedValue<T>(T Value, ulong Version);
