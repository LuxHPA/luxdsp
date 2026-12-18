// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Server.Logging;

/// <summary>
/// A log filter in the directive syntax of <c>LUXDSP_LOG_LEVEL</c>: comma-separated <c>level</c>,
/// <c>target=level</c> or <c>target</c> (debug), such as <c>info</c> or <c>luxdsp=debug,info</c>. A target
/// is a prefix of the category, compared without case and with <c>::</c> between its parts, so <c>luxdsp</c>
/// covers the server's own code. The longest matching target decides; a category no directive matches logs
/// nothing. A bare level leaves the .NET libraries (<c>microsoft</c>, <c>system</c>) at errors unless a directive
/// names them. Directives that cannot be read are ignored; with none left, only errors are logged
/// </summary>
public sealed class LogFilter
{
    #region Static fields

    /// <summary>
    /// The targets of the .NET libraries
    /// </summary>
    private static readonly string[] s_libraryTargets = ["microsoft", "system"];

    #endregion

    #region Fields

    /// <summary>
    /// The directives, the longest target first
    /// </summary>
    private readonly List<Directive> _directives;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the filter of <paramref name="directives"/>
    /// </summary>
    /// <param name="directives">The directives, the longest target first</param>
    private LogFilter(List<Directive> directives)
    {
        this._directives = directives;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the directives of <paramref name="directives"/>, ignoring the ones that cannot be read
    /// </summary>
    /// <param name="directives">The comma-separated directives</param>
    /// <returns>The filter</returns>
    public static LogFilter Parse(string directives)
    {
        List<Directive> parsed = new List<Directive>();
        foreach (string directive in directives.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = directive.Split('=', 2);
            string? target = null;
            LogLevel level = LogLevel.None;
            if (parts.Length == 1)
            {
                LogLevel? bare = LevelOf(parts[0]);
                target = bare is not null ? string.Empty : parts[0];
                level = bare ?? LogLevel.Debug;
            }
            else
            {
                LogLevel? named = LevelOf(parts[1]);
                if (named is not null)
                {
                    target = parts[0];
                    level = named.Value;
                }
            }
            if (target is not null)
                parsed.Add(new Directive(target.ToLowerInvariant(), level));
        }

        // Without a directive that can be read, only errors
        if (parsed.Count == 0)
            parsed.Add(new Directive(string.Empty, LogLevel.Error));

        // A bare level is for the server: the libraries of .NET keep their errors unless a directive names them
        if (parsed.Any(directive => directive.Target.Length == 0))
        {
            foreach (string library in s_libraryTargets)
            {
                if (parsed.All(directive => directive.Target != library))
                    parsed.Add(new Directive(library, LogLevel.Error));
            }
        }

        // The longest target first: the first match is the most specific
        parsed.Sort((left, right) => right.Target.Length.CompareTo(left.Target.Length));
        return new LogFilter(parsed);
    }

    /// <summary>
    /// Whether <paramref name="target"/>, a category in lower case with <c>::</c> between its parts, logs at
    /// <paramref name="level"/>
    /// </summary>
    /// <param name="target">The category</param>
    /// <param name="level">The level of the event</param>
    /// <returns>Whether the event is logged</returns>
    public bool Enables(string target, LogLevel level)
    {
        foreach (Directive directive in this._directives)
        {
            if (target.StartsWith(directive.Target, StringComparison.Ordinal))
                return directive.Level != LogLevel.None && level >= directive.Level;
        }
        return false;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The level named by <paramref name="text"/>, or <see langword="null"/> when it names none
    /// </summary>
    /// <param name="text">The text of a level</param>
    /// <returns>The level, or <see langword="null"/></returns>
    private static LogLevel? LevelOf(string text) => text.ToLowerInvariant() switch
    {
        "off" => LogLevel.None,
        "error" => LogLevel.Error,
        "warn" => LogLevel.Warning,
        "info" => LogLevel.Information,
        "debug" => LogLevel.Debug,
        _ => null,
    };

    #endregion

    #region Nested classes

    /// <summary>
    /// A directive: the categories it covers and the least severe level they log
    /// </summary>
    /// <param name="Target">The prefix of the categories, in lower case; empty for every category</param>
    /// <param name="Level">The least severe level logged, <see cref="LogLevel.None"/> for none</param>
    private sealed record Directive(string Target, LogLevel Level);

    #endregion
}
