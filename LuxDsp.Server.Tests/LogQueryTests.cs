// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Api;
using LuxHPA.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The query of the logs
/// </summary>
public sealed class LogQueryTests
{
    #region Public methods

    /// <summary>
    /// Every field is read, and each has its value without it
    /// </summary>
    [Fact]
    public void TheFieldsAreRead()
    {
        Assert.Equal(new LogQuery<ServerLogLevel>(0, 200, ServerLogLevel.Debug, null, false), Read("", true));
        Assert.Equal(
            new LogQuery<ServerLogLevel>(12, 50, ServerLogLevel.Warn, "p", true),
            Read("?after=12&limit=50&level=warn&player=p&newest=true", true));
    }

    /// <summary>
    /// A field that is unknown, repeated or not valid is refused, and so is the player in the log of a player
    /// </summary>
    /// <param name="query">The query</param>
    [Theory]
    [InlineData("?other=1")]
    [InlineData("?after=1&after=2")]
    [InlineData("?after=-1")]
    [InlineData("?limit=0")]
    [InlineData("?limit=201")]
    [InlineData("?level=Warn")]
    [InlineData("?newest=1")]
    [InlineData("?player=p")]
    public void AnotherFieldIsRefused(string query) => Assert.Throws<ApiError>(() => Read(query, false));

    #endregion

    #region Private methods

    /// <summary>
    /// Reads a query
    /// </summary>
    /// <param name="query">The query, from its question mark</param>
    /// <param name="players">Whether the log takes a player</param>
    /// <returns>The lines asked for</returns>
    private static LogQuery<ServerLogLevel> Read(string query, bool players) =>
        LogQuery<ServerLogLevel>.Read(new QueryCollection(QueryHelpers.ParseQuery(query)), ServerLogLevel.Debug, players);

    #endregion
}
