// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Primitives;
using LuxHPA.Common.BaseModels;
using System.Globalization;

namespace LuxDsp.Server.Api;

/// <summary>
/// The log lines a request asks for
/// </summary>
/// <typeparam name="TLevel">The levels of the log</typeparam>
/// <param name="After">The sequence the lines follow</param>
/// <param name="Limit">The most lines</param>
/// <param name="Level">The least severe level</param>
/// <param name="Player">The player the lines are about; <see langword="null"/> for any</param>
/// <param name="Newest">Whether the newest lines are asked for, instead of the first ones</param>
public sealed record LogQuery<TLevel>(ulong After, int Limit, TLevel Level, string? Player, bool Newest)
    where TLevel : struct, Enum
{
    #region Constants

    /// <summary>
    /// The most lines of a page
    /// </summary>
    private const int Page = 200;

    #endregion

    #region Public methods

    /// <summary>
    /// Reads <c>after</c>, <c>limit</c>, <c>level</c>, <c>newest</c> and, for a log of more players, <c>player</c>. A
    /// field that is unknown, repeated or not valid is refused, in the order of the query.
    /// </summary>
    /// <param name="query">The query of the request</param>
    /// <param name="level">The level without the field</param>
    /// <param name="players">Whether the log takes <c>player</c></param>
    /// <returns>The lines asked for</returns>
    public static LogQuery<TLevel> Read(IQueryCollection query, TLevel level, bool players)
    {
        LogQuery<TLevel> read = new LogQuery<TLevel>(0, Page, level, null, false);
        foreach (KeyValuePair<string, StringValues> field in query)
        {
            string name = field.Key;
            if (field.Value.Count != 1)
                throw ApiError.BadField(name);
            string value = field.Value[0]!;
            switch (name)
            {
                case "after":
                    read = read with { After = Number(name, value) };
                    break;
                case "limit":
                    ulong limit = Number(name, value);
                    if (limit == 0 || limit > Page)
                    {
                        throw ApiError.BadRequest(
                            new ErrorParameter("field", name),
                            new ErrorParameter("min", 1),
                            new ErrorParameter("max", Page));
                    }

                    read = read with { Limit = (int)limit };
                    break;
                case "level":
                    TLevel[] levels = Enum.GetValues<TLevel>();
                    int index = Array.FindIndex(levels, candidate => candidate.ToString().ToLowerInvariant() == value);
                    if (index < 0)
                        throw ApiError.BadField(name);
                    read = read with { Level = levels[index] };
                    break;
                case "player" when players:
                    read = read with { Player = value };
                    break;
                case "newest":
                    if (value != "true" && value != "false")
                        throw ApiError.BadField(name);
                    read = read with { Newest = value == "true" };
                    break;
                default:
                    throw ApiError.BadField(name);
            }
        }

        return read;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The number in a field
    /// </summary>
    /// <param name="name">The name of the field</param>
    /// <param name="value">The text of the field</param>
    /// <returns>The number</returns>
    private static ulong Number(string name, string value) =>
        ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong number)
            ? number
            : throw ApiError.BadField(name);

    #endregion
}
