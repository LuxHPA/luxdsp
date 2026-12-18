// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Players;
using LuxDsp.Server.Logging;
using LuxDsp.Sources;
using LuxHPA.Api;
using System.Diagnostics;
using LogLevel = LuxHPA.Protocol.Messages.LogLevel;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The lines the server keeps of each player, and the lines it limits
/// </summary>
public sealed class ServerLogTests
{
    #region Public methods

    /// <summary>
    /// A player keeps its 2000 newest lines, and the lines it dropped become one warning before the lines of the batch
    /// </summary>
    [Fact]
    public void APlayerKeepsItsNewestLinesAndWarnsOfTheDroppedOnes()
    {
        ServerLog log = ServerLog.Install(null);
        log.KeepPlayerLines(new PlayerLogBatch(
            "player-a", 0, Enumerable.Range(0, 2100).Select(index => new ReceivedLogLine((uint)index, 1000, LogLevel.Debug, "player", $"line {index}")).ToList()));
        log.KeepPlayerLines(new PlayerLogBatch("player-a", 7, [new ReceivedLogLine(5000, 2000, LogLevel.Info, "player", "after the gap")]));
        log.KeepPlayerLines(new PlayerLogBatch("player-b", 0, [new ReceivedLogLine(1, 3000, LogLevel.Error, "player", "other player")]));

        PlayerLogPage newest = log.PlayerLines("player-a", 0, 200, PlayerLogLevel.Debug, true);
        Assert.Equal(2102ul, newest.LatestSequence);
        Assert.Equal("line 2099", newest.Lines[^3].Message);
        Assert.Equal(PlayerLogLevel.Warn, newest.Lines[^2].Level);
        Assert.Equal("7 log lines dropped by the player", newest.Lines[^2].Message);
        Assert.Equal("after the gap", newest.Lines[^1].Message);

        PlayerLogPage oldest = log.PlayerLines("player-a", 0, 1, PlayerLogLevel.Debug, false);
        Assert.Equal("line 102", Assert.Single(oldest.Lines).Message);

        PlayerLogPage info = log.PlayerLines("player-a", 0, 200, PlayerLogLevel.Info, false);
        Assert.Equal(["7 log lines dropped by the player", "after the gap"], info.Lines.Select(line => line.Message));
        Assert.Equal("other player", Assert.Single(log.PlayerLines("player-b", 0, 200, PlayerLogLevel.Debug, false).Lines).Message);
    }


    /// <summary>
    /// Within its period only the first line of a reason is written, the others are summed up in one line once the
    /// period ends, and a reason of its own is not held back
    /// </summary>
    [Fact]
    public void TheLinesOfAReasonAreSummedUpOncePerPeriod()
    {
        ServerLog log = ServerLog.Install(null);
        ILogger logger = log.CreateLogger("LuxDsp.Server.Security.OriginGate");

        for (int i = 0; i < 5; i++)
            logger.LogLimited(Microsoft.Extensions.Logging.LogLevel.Warning, "request refused: origin peer=10.0.0.9", $"request refused {i}");
        logger.LogLimited(Microsoft.Extensions.Logging.LogLevel.Warning, "request refused: origin peer=10.0.0.10", "other peer");
        log.SumUp(Stopwatch.GetTimestamp());
        Assert.Equal(["request refused 0", "other peer"], log.Lines(0, 200, ServerLogLevel.Debug, null, false).Lines.Select(line => line.Message));

        log.SumUp(Stopwatch.GetTimestamp() + (long)(ServerLog.LimitPeriod.TotalSeconds * Stopwatch.Frequency));
        ServerLogLine summary = log.Lines(0, 200, ServerLogLevel.Debug, null, false).Lines[^1];
        Assert.Equal("4 more: request refused: origin peer=10.0.0.9", summary.Message);
        Assert.Equal(ServerLogLevel.Warn, summary.Level);
        Assert.Equal(3, log.Lines(0, 200, ServerLogLevel.Debug, null, false).Lines.Count);
    }

    #endregion
}
