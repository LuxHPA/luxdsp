// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;

namespace LuxDsp.Control;

/// <summary>
/// The publication of <see cref="IPlayerControl.Players"/>
/// </summary>
public static class PlayerList
{
    #region Public methods

    /// <summary>
    /// Publishes the players when they differ from the published ones
    /// </summary>
    /// <param name="published">The players published</param>
    /// <param name="players">The players the music server lists now</param>
    public static void PublishChanged(
        this Watch<IReadOnlyList<PlayerEntry>> published, IReadOnlyList<PlayerEntry> players)
    {
        if (!players.SequenceEqual(published.Current.Value))
            published.Publish(players);
    }

    #endregion
}
