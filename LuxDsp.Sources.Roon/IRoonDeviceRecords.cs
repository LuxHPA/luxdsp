// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Roon;

/// <summary>
/// The players whose device the control of Roon has set up, on each transport: from then on the device is the user's to
/// enable or disable in Roon, and the control enables it no more
/// </summary>
public interface IRoonDeviceRecords
{
    /// <summary>
    /// The players whose device is set up
    /// </summary>
    /// <param name="transport">The transport of the devices</param>
    /// <param name="cancellationToken">Cancels the read</param>
    /// <returns>The ids of the players</returns>
    /// <exception cref="System.Data.Common.DbException">The store cannot be read</exception>
    Task<IReadOnlySet<string>> SetUpAsync(TransportKind transport, CancellationToken cancellationToken);

    /// <summary>
    /// Records the device of <paramref name="playerId"/> as set up
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="transport">The transport of the device</param>
    /// <param name="cancellationToken">Cancels the write</param>
    /// <exception cref="System.Data.Common.DbException">The store cannot be written</exception>
    Task MarkSetUpAsync(string playerId, TransportKind transport, CancellationToken cancellationToken);
}
