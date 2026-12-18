// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The level of the server log chosen from the API, in the <c>log_level_id</c> column of <c>runtime_settings</c>. The
/// level is the <see cref="ServerLogLevel"/> of the API, because the server log is built on the log types of the API
/// </summary>
public sealed class ServerLogLevelStore : SqliteStore
{
    #region Constructor

    /// <summary>
    /// Creates the store
    /// </summary>
    /// <param name="database">The database</param>
    public ServerLogLevelStore(SqliteDatabase database)
        : base(database)
    {
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The level last saved
    /// </summary>
    /// <returns>The level, or <see langword="null"/> when it was never saved</returns>
    public async Task<ServerLogLevel?> LoadAsync()
    {
        if (await this.ScalarAsync("SELECT log_level_id FROM runtime_settings", CancellationToken.None) is long stored)
            return this.Domains.Value<ServerLogLevel>(ServerSchema.LogLevels, stored);
        return null;
    }

    /// <summary>
    /// Saves <paramref name="level"/>
    /// </summary>
    /// <param name="level">The level to save</param>
    public async Task SaveAsync(ServerLogLevel level) =>
        await this.ExecuteAsync(
            "UPDATE runtime_settings SET log_level_id = $level",
            CancellationToken.None,
            new CommandParameter("$level", this.Domains.Id(ServerSchema.LogLevels, level)));

    #endregion
}
