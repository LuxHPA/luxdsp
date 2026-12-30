// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Transports.Raat;

/// <summary>
/// Where the configuration the Core gives the devices of the players is stored
/// </summary>
public interface IRaatDeviceRecords
{
    /// <summary>
    /// The configuration of the device of <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="cancellationToken">Cancels the read</param>
    /// <returns>The configuration, in JSON; <see langword="null"/> before the Core stores one</returns>
    /// <exception cref="System.Data.Common.DbException">The store cannot be read</exception>
    Task<string?> ReadConfigurationAsync(string playerId, CancellationToken cancellationToken);

    /// <summary>
    /// Stores the configuration of the device of <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="configuration">The configuration, in JSON; <see langword="null"/> clears it</param>
    /// <exception cref="System.Data.Common.DbException">The store cannot be written</exception>
    Task SaveConfigurationAsync(string playerId, string? configuration);
}
