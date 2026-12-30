// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Transports.Raat;

/// <summary>
/// Where what the devices of the players keep is stored
/// </summary>
public interface IRaatDeviceRecords
{
    /// <summary>
    /// The device of <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="cancellationToken">Cancels the read</param>
    /// <returns>The device; <see langword="null"/> before the Core set anything</returns>
    /// <exception cref="System.Data.Common.DbException">The store cannot be read</exception>
    Task<RaatDeviceRecord?> ReadAsync(string playerId, CancellationToken cancellationToken);

    /// <summary>
    /// Stores the device of <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="device">The device</param>
    /// <exception cref="System.Data.Common.DbException">The store cannot be written</exception>
    Task SaveAsync(string playerId, RaatDeviceRecord device);
}

/// <summary>
/// What the device of a player keeps for the Core
/// </summary>
/// <param name="Volume">The volume the Core set, 0 to 100</param>
/// <param name="Muted">Whether the Core muted the device</param>
/// <param name="Configuration">The configuration the Core stored, in JSON; <see langword="null"/> before it stores one</param>
public sealed record RaatDeviceRecord(int Volume, bool Muted, string? Configuration);
