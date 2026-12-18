// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Lms;

/// <summary>
/// Where the source of Don't Stop The Music last seen on each LMS player is kept, so that the radio turned off, which
/// LMS records as the source <c>0</c>, comes back on with that source, also after a restart
/// </summary>
public interface ILmsRadioSources
{
    /// <summary>
    /// The source saved for <paramref name="playerId"/>
    /// </summary>
    /// <param name="playerId">The id of the LMS player</param>
    /// <param name="cancellationToken">Cancels the read</param>
    /// <returns>The source, or <see langword="null"/> when none is saved</returns>
    /// <exception cref="System.Data.Common.DbException">The store cannot be read</exception>
    Task<string?> GetAsync(string playerId, CancellationToken cancellationToken);

    /// <summary>
    /// Saves <paramref name="source"/> for <paramref name="playerId"/>, replacing the previous one
    /// </summary>
    /// <param name="playerId">The id of the LMS player</param>
    /// <param name="source">The source</param>
    /// <param name="cancellationToken">Cancels the write</param>
    /// <exception cref="System.Data.Common.DbException">The store cannot be written</exception>
    Task SaveAsync(string playerId, string source, CancellationToken cancellationToken);
}
