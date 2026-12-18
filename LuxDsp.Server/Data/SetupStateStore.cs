// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// Whether the setup wizard was completed, in the <c>setup_completed_at</c> column of <c>runtime_settings</c>
/// </summary>
public sealed class SetupStateStore : SqliteStore
{
    #region Constructor

    /// <summary>
    /// Creates the store
    /// </summary>
    /// <param name="database">The database</param>
    public SetupStateStore(SqliteDatabase database)
        : base(database)
    {
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Whether the setup wizard was completed
    /// </summary>
    /// <param name="cancellation">Cancels the read</param>
    /// <returns>Whether the completion is recorded</returns>
    public async Task<bool> IsCompletedAsync(CancellationToken cancellation) =>
        (long)(await this.ScalarAsync("SELECT setup_completed_at IS NOT NULL FROM runtime_settings", cancellation))! == 1;

    /// <summary>
    /// Records the completion of the setup wizard, unless it is recorded already
    /// </summary>
    /// <param name="cancellation">Cancels the write</param>
    public async Task CompleteAsync(CancellationToken cancellation) =>
        await this.ExecuteAsync("UPDATE runtime_settings SET setup_completed_at = unixepoch() WHERE setup_completed_at IS NULL", cancellation);

    #endregion
}
