// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace LuxDsp.Sources.Tests;

/// <summary>
/// A log that keeps its lines
/// </summary>
/// <typeparam name="T">What writes them</typeparam>
internal sealed class MemoryLogger<T> : ILogger<T>
{
    #region Public methods

    /// <inheritdoc/>
    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter) => this.Lines.Enqueue(formatter(state, exception));

    /// <inheritdoc/>
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <inheritdoc/>
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    #endregion

    #region Properties

    /// <summary>
    /// The lines, in order
    /// </summary>
    public ConcurrentQueue<string> Lines { get; } = new ConcurrentQueue<string>();

    #endregion
}
