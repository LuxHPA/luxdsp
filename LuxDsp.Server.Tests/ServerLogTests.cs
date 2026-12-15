using LuxDsp.Engine.Players;
using LuxDsp.Server.Logging;
using LuxHPA.Api;
using LogLevel = LuxHPA.Protocol.Messages.LogLevel;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The lines the server keeps of each player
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

    #endregion
}
