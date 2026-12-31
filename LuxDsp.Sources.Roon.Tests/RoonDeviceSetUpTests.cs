// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.RoonBroker.Protocol;
using LuxHPA.RoonBroker.Tests;

namespace LuxDsp.Sources.Roon.Tests;

/// <summary>
/// The set up of the device of a player in Roon, once in the life of the player
/// </summary>
public sealed class RoonDeviceSetUpTests
{
    #region Public methods

    /// <summary>
    /// The disabled device of a new player is enabled with the defaults of LuxDSP, and then recorded as set up
    /// </summary>
    [Fact]
    public async Task TheDeviceOfANewPlayerIsEnabledAndRecorded()
    {
        TestCore core = await TestCore.ConnectAsync("02:11:22:33:44:55", configuration: true);
        await core.PublishAsync(TestCore.PlaylistFixture.Frames());

        await using ConnectedControl roon = await ConnectedControl.StartAsync(core);
        await FakeMusicServer.UntilAsync(() => roon.Records.Players.ContainsKey(ConnectedControl.PlayerId));

        Assert.True(core.Configuration!.DefaultsVerifiedAtEnable);
        Assert.Equal(1, roon.DefaultsSet);
    }

    /// <summary>
    /// The device of a player set up, which the user then disables, stays disabled, also when the player comes back
    /// </summary>
    [Fact]
    public async Task ADeviceTheUserDisablesStaysDisabled()
    {
        await using ConnectedControl roon = await ConnectedControl.StartAsync();
        await FakeMusicServer.UntilAsync(() => roon.Records.Players.ContainsKey(ConnectedControl.PlayerId));

        // The control lists the players it read after the step of their devices
        await roon.Core.PublishAsync(Device(false));
        await roon.PlayersAsync(0);
        roon.Link.Dispose();
        using IPlayerLink back = roon.Attach();
        await roon.Core.PublishAsync(Device(true));
        await roon.PlayersAsync(1);

        Assert.Equal(0, roon.DefaultsSet);
        Assert.DoesNotContain(roon.Core.CallLog, call => ConnectedControl.MethodOf(call.Signature) == "Enable");
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The device 10 of the player, as the Core pushes it after a change
    /// </summary>
    /// <param name="enabled">Whether it is enabled</param>
    /// <returns>The frame of the device</returns>
    private static Frame Device(bool enabled)
    {
        WireWriter fields = new WireWriter().Int32(1).String("02:11:22:33:44:55");
        if (enabled)
            fields.Int32(2).Boolean(true).Int32(3).UInt64(25);
        return TestCore.Push(10, 4, fields.Int32(4).String("aa").Int32(0));
    }

    #endregion
}
