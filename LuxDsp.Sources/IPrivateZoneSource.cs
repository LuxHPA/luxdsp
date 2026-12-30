// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources;

/// <summary>
/// A source whose music server can hide the zone of a player from its other apps
/// </summary>
public interface IPrivateZoneSource : ISource
{
    /// <summary>
    /// Reads whether the zone of a player is private
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <returns>Whether it is; <see langword="null"/> for a player without a session, or whose zone cannot be private</returns>
    bool? IsPrivate(string playerId);

    /// <summary>
    /// Makes the zone of a player private or not. A change stops its playback.
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="isPrivate">Whether to make it private</param>
    /// <returns><see langword="false"/> for a player without a session, or whose zone cannot be private</returns>
    bool SetPrivate(string playerId, bool isPrivate);
}
