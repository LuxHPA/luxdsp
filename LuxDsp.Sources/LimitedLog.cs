// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;

namespace LuxDsp.Sources;

/// <summary>
/// A log line of a reason that can repeat in bursts: the server log writes the first of its reason within a period,
/// counts the next ones and sums them up in one line once the period ends
/// </summary>
/// <param name="Reason">What the line is about, the same for every line it stands for: the peer and the cause</param>
/// <param name="Message">The text of the line</param>
/// <param name="Player">The id of the player the line concerns, if any</param>
public sealed record LimitedLine(string Reason, string Message, string? Player)
{
    /// <inheritdoc/>
    public override string ToString() => this.Message;
}

/// <summary>
/// Writes <see cref="LimitedLine"/> lines
/// </summary>
public static class LimitedLog
{
    #region Public methods

    /// <summary>
    /// Logs <paramref name="message"/> at <paramref name="level"/> as a line of <paramref name="reason"/>
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="level">The level of the line</param>
    /// <param name="reason">What the line is about: the peer and the cause</param>
    /// <param name="message">The text of the line</param>
    /// <param name="exception">The failure the line reports, if any</param>
    /// <param name="player">The id of the player the line concerns, if any</param>
    public static void LogLimited(
        this ILogger logger, LogLevel level, string reason, string message, Exception? exception = null, string? player = null)
    {
        if (logger.IsEnabled(level))
            logger.Log(level, default, new LimitedLine(reason, message, player), exception, static (line, _) => line.Message);
    }

    #endregion
}
