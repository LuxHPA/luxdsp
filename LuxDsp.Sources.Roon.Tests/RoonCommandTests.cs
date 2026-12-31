// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxHPA.RoonBroker.Api;
using LuxHPA.RoonBroker.Protocol;

namespace LuxDsp.Sources.Roon.Tests;

/// <summary>
/// The commands of a player on its zone in Roon
/// </summary>
public sealed class RoonCommandTests
{
    #region Public methods

    /// <summary>
    /// Each command is a call of the zone or of its endpoint, in the units of Roon
    /// </summary>
    /// <param name="command">The command</param>
    /// <param name="method">The method called</param>
    /// <param name="value">Its argument; <see langword="null"/> for a method without one</param>
    [Theory]
    [MemberData(nameof(Commands))]
    public async Task ACommandReachesTheZone(PlayerCommand command, string method, int? value)
    {
        await using ConnectedControl roon = await ConnectedControl.StartAsync();

        await roon.Control.ExecuteAsync(ConnectedControl.PlayerId, command, roon.Core.Token);

        byte[] sent = await roon.CalledAsync(method, 1);
        Assert.Equal(value is int argument ? new WireWriter().Int32(argument).ToArray() : [], sent);
        Assert.Single(roon.Core.CallLog);
    }

    /// <summary>
    /// An item the queue cannot have is refused without a call
    /// </summary>
    [Fact]
    public async Task AnUnknownQueueItemIsRefused()
    {
        await using ConnectedControl roon = await ConnectedControl.StartAsync();

        ControlException refused = await Assert.ThrowsAsync<ControlException>(() => roon.Control.ExecuteAsync(
            ConnectedControl.PlayerId, new PlayerCommand.PlayFromQueue("first"), roon.Core.Token));

        Assert.Equal(ControlErrorKind.NotFound, refused.Kind);
        Assert.Empty(roon.Core.CallLog);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The commands with the calls they make. The volume is a level in dB, <c>50/101 × (v − 100)</c> for the volume
    /// <c>v</c> of Roon
    /// </summary>
    public static TheoryData<PlayerCommand, string, int?> Commands { get; } = new TheoryData<PlayerCommand, string, int?>
    {
        { new PlayerCommand.Play(), "Play", null },
        { new PlayerCommand.Pause(), "Pause", null },
        { new PlayerCommand.Stop(), "Stop", null },
        { new PlayerCommand.Next(), "Next", null },
        { new PlayerCommand.Previous(), "Previous", null },
        { new PlayerCommand.Seek(12.6), "Seek", 13 },
        { new PlayerCommand.Seek(-3), "Seek", 0 },
        { new PlayerCommand.SetShuffle(true), "SetShuffle", 1 },
        { new PlayerCommand.SetRepeat(RepeatMode.Off), "SetLoop", (int)LoopMode.Disabled },
        { new PlayerCommand.SetRepeat(RepeatMode.All), "SetLoop", (int)LoopMode.Loop },
        { new PlayerCommand.SetRepeat(RepeatMode.One), "SetLoop", (int)LoopMode.LoopOne },
        { new PlayerCommand.SetRadio(true), "SetAutoSwim", 1 },
        { new PlayerCommand.SetVolume(-49.5), "SetVolume", 0 },
        { new PlayerCommand.SetVolume(-29.7), "SetVolume", 40 },
        { new PlayerCommand.StepVolume(2), "IncrementVolume", 2 },
        { new PlayerCommand.SetMute(true), "SetMute", 1 },
    };

    #endregion
}
