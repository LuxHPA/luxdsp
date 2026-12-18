// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;

namespace LuxDsp.Server.Api;

/// <summary>
/// The times of the engine as the API writes them
/// </summary>
internal static class TimeModels
{
    #region Public methods

    /// <summary>
    /// <paramref name="time"/> in UTC as <c>yyyy-MM-dd HH:mm:ss</c>, the form the API carries times in
    /// </summary>
    /// <param name="time">The time to write</param>
    /// <returns>The text of the time</returns>
    public static string ToSqliteText(this DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    #endregion
}
