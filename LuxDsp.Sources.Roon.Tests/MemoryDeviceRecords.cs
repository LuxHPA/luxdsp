// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;
using System.Collections.Concurrent;

namespace LuxDsp.Sources.Roon.Tests;

/// <summary>
/// The devices set up, in memory
/// </summary>
internal sealed class MemoryDeviceRecords : IRoonDeviceRecords
{
    #region Public methods

    /// <inheritdoc/>
    public Task<IReadOnlySet<string>> SetUpAsync(TransportKind transport, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<string>>(this.Players.Keys.ToHashSet());

    /// <inheritdoc/>
    public Task MarkSetUpAsync(string playerId, TransportKind transport, CancellationToken cancellationToken)
    {
        this.Players.TryAdd(playerId, true);
        return Task.CompletedTask;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The ids of the players whose device is set up
    /// </summary>
    public ConcurrentDictionary<string, bool> Players { get; } = new ConcurrentDictionary<string, bool>();

    #endregion
}
