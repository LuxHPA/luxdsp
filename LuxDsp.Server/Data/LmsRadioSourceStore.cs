// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources.Lms;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The sources of Don't Stop The Music of the LMS players, in the <c>lms_radio_sources</c> table
/// </summary>
public sealed class LmsRadioSourceStore : SqliteStore, ILmsRadioSources
{
    #region Constructor

    /// <summary>
    /// Creates the store
    /// </summary>
    /// <param name="database">The database</param>
    public LmsRadioSourceStore(SqliteDatabase database)
        : base(database)
    {
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public async Task<string?> GetAsync(string playerId, CancellationToken cancellationToken) =>
        await this.ScalarAsync(
            "SELECT provider FROM lms_radio_sources WHERE lms_player_key = $player",
            cancellationToken,
            new CommandParameter("$player", playerId)) as string;

    /// <inheritdoc/>
    public async Task SaveAsync(string playerId, string source, CancellationToken cancellationToken) =>
        await this.ExecuteAsync(
            @"INSERT INTO lms_radio_sources (lms_player_key, provider) VALUES ($player, $provider)
            ON CONFLICT (lms_player_key) DO UPDATE SET provider = excluded.provider",
            cancellationToken,
            new CommandParameter("$player", playerId),
            new CommandParameter("$provider", source));

    #endregion
}
