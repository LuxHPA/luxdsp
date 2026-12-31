// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;

namespace LuxDsp.Sources.Roon.Tests;

/// <summary>
/// No device set up
/// </summary>
internal sealed class NoRecords : IRoonDeviceRecords
{
    #region Public methods

    /// <inheritdoc/>
    public Task<IReadOnlySet<string>> SetUpAsync(TransportKind transport, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());

    /// <inheritdoc/>
    public Task MarkSetUpAsync(string playerId, TransportKind transport, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    #endregion
}
