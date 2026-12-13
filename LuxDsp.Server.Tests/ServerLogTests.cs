using Microsoft.Extensions.Logging;
using LuxDsp.Server.Logging;
using LuxHPA.Api;
using System.Text;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The lines the server log keeps for the API: their player, their length and the pages the API reads
/// </summary>
public sealed class ServerLogTests
{
    #region Public methods

    /// <summary>
    /// The player of a line is the one of its event, otherwise the one of the innermost scope that names one
    /// </summary>
    [Fact]
    public void TheEventOrTheInnermostScopeNamesThePlayer()
    {
        ServerLog log = ServerLog.Install(null);
        ILogger logger = log.CreateLogger("LuxDsp.Tests.Scopes");

        logger.LogError("outside");
        using (logger.BeginScope(new Dictionary<string, object?> { ["player_id"] = "outer" }))
        {
            logger.LogError("in the outer scope");
            using (logger.BeginScope("no player"))
            using (logger.BeginScope(new Dictionary<string, object?> { ["player_id"] = "inner" }))
                logger.LogError("in the inner scope");
            logger.LogError("named {player_id}", "own");
        }

        ServerLogPage page = log.Lines(0, 10, ServerLogLevel.Trace, null, false);
        Assert.Equal([null, "outer", "inner", "own"], page.Lines.Select(line => line.PlayerId));
        Assert.Equal("luxdsp::tests::scopes", page.Lines[0].Target);
        Assert.Equal(["in the inner scope"], log.Lines(0, 10, ServerLogLevel.Trace, "inner", false).Lines.Select(line => line.Message));
    }

    /// <summary>
    /// A message over 2048 UTF-8 bytes is cut at a character boundary, and an exception adds its message
    /// </summary>
    [Fact]
    public void ALongMessageIsCutAtACharacterBoundary()
    {
        ServerLog log = ServerLog.Install(null);
        ILogger logger = log.CreateLogger("LuxDsp.Tests.Length");

        logger.LogError("a" + new string('é', 2000));
        logger.LogError(new InvalidOperationException("broken"), "failed");

        IReadOnlyList<ServerLogLine> lines = log.Lines(0, 10, ServerLogLevel.Trace, null, false).Lines;
        Assert.Equal(2047, Encoding.UTF8.GetByteCount(lines[0].Message));
        Assert.Equal("a" + new string('é', 1023), lines[0].Message);
        Assert.Equal("failed error=broken", lines[1].Message);
    }

    /// <summary>
    /// A page holds the oldest lines after a sequence, or the newest ones, at a level or more severe
    /// </summary>
    [Fact]
    public void APageHoldsTheOldestOrTheNewestLines()
    {
        ServerLog log = ServerLog.Install(null);
        ILogger logger = log.CreateLogger("LuxDsp.Tests.Pages");

        for (int line = 1; line <= 5; line++)
            logger.LogError("line {Line}", line);
        logger.LogWarning("filtered out");

        Assert.Equal(["line 1", "line 2"], log.Lines(0, 2, ServerLogLevel.Trace, null, false).Lines.Select(line => line.Message));
        Assert.Equal(["line 4", "line 5"], log.Lines(0, 2, ServerLogLevel.Trace, null, true).Lines.Select(line => line.Message));
        Assert.Equal(["line 4", "line 5"], log.Lines(3, 10, ServerLogLevel.Error, null, false).Lines.Select(line => line.Message));
        Assert.Equal(5UL, log.Lines(0, 1, ServerLogLevel.Error, null, false).LatestSequence.Value);
        Assert.Equal(ServerLogLevel.Error, log.Level);
    }

    #endregion
}
