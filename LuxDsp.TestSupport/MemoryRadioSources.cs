// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources.Lms;
using System.Collections.Concurrent;

namespace LuxDsp.TestSupport;

/// <summary>
/// The sources of Don't Stop The Music kept in memory
/// </summary>
internal sealed class MemoryRadioSources : ILmsRadioSources
{
    #region Public methods

    /// <summary>
    /// The source of each player
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="cancellationToken">Unused: the read is immediate</param>
    /// <returns>The source of <paramref name="playerId"/>, or <see langword="null"/> when it has none</returns>
    public Task<string?> GetAsync(string playerId, CancellationToken cancellationToken)
    {
        return Task.FromResult(this.Sources.GetValueOrDefault(playerId));
    }

    /// <summary>
    /// Keeps <paramref name="source"/> as the source of <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <param name="source">The source of Don't Stop The Music</param>
    /// <param name="cancellationToken">Unused: the write is immediate</param>
    public Task SaveAsync(string playerId, string source, CancellationToken cancellationToken)
    {
        this.Sources[playerId] = source;
        return Task.CompletedTask;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The source of each player, by player id
    /// </summary>
    public ConcurrentDictionary<string, string> Sources { get; } = new ConcurrentDictionary<string, string>();

    #endregion
}
