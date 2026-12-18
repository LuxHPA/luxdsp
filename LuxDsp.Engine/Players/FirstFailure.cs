// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Engine.Players;

/// <summary>
/// The first failure reported by tasks that run together and end each other; later ones are dropped
/// </summary>
/// <typeparam name="T">The kind of failure</typeparam>
internal sealed class FirstFailure<T> where T : Exception
{
    #region Fields

    /// <summary>
    /// The first failure reported
    /// </summary>
    private T? _value;

    #endregion

    #region Public methods

    /// <summary>
    /// Records <paramref name="error"/> unless a failure is already recorded
    /// </summary>
    /// <param name="error">The failure</param>
    public void Set(T error) => Interlocked.CompareExchange(ref this._value, error, null);

    #endregion

    #region Properties

    /// <summary>
    /// The first failure reported; <see langword="null"/> while none is
    /// </summary>
    public T? Value => Volatile.Read(ref this._value);

    #endregion
}
