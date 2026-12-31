// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Control;
using LuxDsp.Sources.Tests;
using LuxDsp.Transports.SlimProto;
using LuxHPA.RoonBroker;
using LuxHPA.RoonBroker.Protocol;
using LuxHPA.RoonBroker.Tests;

namespace LuxDsp.Sources.Roon.Tests;

/// <summary>
/// The connections of the control of Roon and what it reads from the library
/// </summary>
public sealed class RoonPlayerControlTests
{
    #region Public methods

    /// <summary>
    /// The feeds and the players that still hold the control of the source before take and leave players on it after it
    /// is disposed: a failure there stops the server
    /// </summary>
    [Fact]
    public async Task ADisposedControlStillTakesAndLeavesPlayers()
    {
        RoonPlayerControl control = new RoonPlayerControl(
            "127.0.0.1",
            [1],
            SlimProtoTransport.Kind,
            player => new RoonSqueezeboxKey(player.Mac.ToArray()),
            _ => { },
            new NoRecords(),
            NullLogger.Instance);
        await control.DisposeAsync();

        control.Follow("player").Dispose();
        control.Attach(new PlayerIdentity("player", "Player", new MacAddress([2, 0, 0, 0, 0, 1]), false)).Dispose();
    }

    /// <summary>
    /// The control connects again after the Core closes the connection, and lists the player again
    /// </summary>
    [Fact]
    public async Task TheControlConnectsAgain()
    {
        await using ConnectedControl roon = await ConnectedControl.StartAsync();
        await using TestCore next = await ConnectedControl.StartCoreAsync();

        roon.Core.Disconnect();
        await roon.PlayersAsync(0);
        Assert.Equal(ControlState.Unreachable, await StateAfterAsync(roon.Control, ControlState.Connected));
        roon.Next(next);
        await roon.PlayersAsync(1);

        Assert.Equal(ControlState.Connected, roon.Control.State.Current.Value);
    }

    /// <summary>
    /// A command on a connection the Core closed finds the Core out of reach
    /// </summary>
    [Fact]
    public async Task ACommandOnADroppedSessionFindsRoonOutOfReach()
    {
        await using ConnectedControl roon = await ConnectedControl.StartAsync();
        roon.Core.Responder = (_, _) =>
        {
            roon.Core.Disconnect();
            return [];
        };

        ControlException refused = await Assert.ThrowsAsync<ControlException>(
            () => roon.Control.GetAlbumAsync("album:8", 0, 1, roon.Core.Token));

        Assert.Equal(ControlErrorKind.Unavailable, refused.Kind);
        Assert.Equal("roon_unreachable", refused.Message);
    }

    /// <summary>
    /// Every album of an artist but the one shown is reached, also past the longest page of a request
    /// </summary>
    [Fact]
    public async Task EveryAlbumOfAnArtistIsReached()
    {
        const int count = 250;
        await using ConnectedControl roon = await ConnectedControl.StartAsync();
        Dictionary<string, ulong> answers = new Dictionary<string, ulong>
        {
            ["GetAlbumLite"] = 341,
            ["GetPerformerLite"] = 250,
            ["VirtualAlbumQuery"] = 293,
        };
        await roon.Core.PublishAsync(
            TestCore.Define(
                53,
                "AlbumLite",
                new TestCore.MemberDefinition("AlbumId", 1),
                new TestCore.MemberDefinition("MainPerformers", 23)),
            TestCore.Define(54, "DataList<Sooloos.Broker.Api.PerformerLite>"),
            TestCore.Define(55, "VirtualQueryElement", new TestCore.MemberDefinition("Data", 23)),
            new Frame(
                8,
                null,
                new WireWriter().UInt32(232).String("Sooloos.Broker.Api.VirtualAlbumLiteQuery::Page").ToArray()));
        roon.Core.Responder = (target, signature) =>
        {
            string method = ConnectedControl.MethodOf(signature);
            if (method == "GetAlbumLite")
            {
                _ = roon.Core.PublishAsync(
                    TestCore.Push(340, 54, new WireWriter().Int32(1).UInt64(250)) with { Header = 3 },
                    TestCore.Push(
                        341, 53, new WireWriter().Int32(1).Int64(8).Int32(2).UInt64(340).Int32(0)) with { Header = 3 });
            }
            else if (method == "VirtualAlbumQuery")
            {
                _ = roon.Core.PublishAsync(
                    TestCore.Push(293, 52, new WireWriter().Int32(1).Int32(count).Int32(0)) with { Header = 3 });
            }
            else if (method == "RetainPage")
            {
                int page = new WireReader(roon.Core.CallLog.Last().Arguments).Int32();
                _ = roon.Core.PublishAsync(PageFrames(page, Math.Min(100, count - page * 100)));
            }
            return ConnectedControl.Answer(signature, answers);
        };

        ArtistDetail artist = await roon.Control.GetArtistAlbumsAsync("album:8", 200, 50, roon.Core.Token);

        Assert.Equal(count - 1, artist.Albums.Total);
        Assert.Equal(49, artist.Albums.Items.Count);
        Assert.Equal("album:249", artist.Albums.Items[artist.Albums.Items.Count - 1].Ref);
    }

    /// <summary>
    /// An image comes from the HTTP server of the Core; one it does not have is not found
    /// </summary>
    [Fact]
    public async Task AnImageComesFromTheCore()
    {
        await using LoopbackServer images = await LoopbackServer.StartAsync(async context =>
        {
            if (context.Request.Path.Value != "/image/a1.64.jpg")
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            context.Response.ContentType = "image/png";
            await context.Response.Body.WriteAsync(new byte[] { 1, 2 });
        });
        await using ConnectedControl roon = await ConnectedControl.StartAsync(images.Address.Port);

        ControlImage image = await roon.Control.GetImageAsync("a1", 64, roon.Core.Token);
        Assert.Equal([1, 2], image.Content);
        Assert.Equal("image/png", image.ContentType);

        ControlException missing = await Assert.ThrowsAsync<ControlException>(
            () => roon.Control.GetImageAsync("a2", 64, roon.Core.Token));
        Assert.Equal(ControlErrorKind.NotFound, missing.Kind);
        ControlException refused = await Assert.ThrowsAsync<ControlException>(
            () => roon.Control.GetImageAsync("../a", 64, roon.Core.Token));
        Assert.Equal(ControlErrorKind.NotFound, refused.Kind);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The state of a control once it leaves another
    /// </summary>
    /// <param name="control">The control</param>
    /// <param name="left">The state it leaves</param>
    /// <returns>The next state</returns>
    private static async Task<ControlState> StateAfterAsync(RoonPlayerControl control, ControlState left)
    {
        WatchedValue<ControlState> state = control.State.Current;
        while (state.Value == left)
        {
            await control.State.ChangedSince(state.Version).WaitAsync(TimeSpan.FromSeconds(5));
            state = control.State.Current;
        }
        return state.Value;
    }

    /// <summary>
    /// The albums of a page of the query 293 with their event, each album with its index in the query as its id
    /// </summary>
    /// <param name="page">The number of the page</param>
    /// <param name="count">The number of albums</param>
    /// <returns>The frames of the page</returns>
    private static Frame[] PageFrames(int page, int count)
    {
        List<Frame> frames = new List<Frame>();
        ulong[] elements = new ulong[count];
        for (int index = 0; index < count; index++)
        {
            int album = page * 100 + index;
            ulong data = (ulong)(1000 + album);
            elements[index] = (ulong)(2000 + album);
            frames.Add(TestCore.Push(data, 53, new WireWriter().Int32(1).Int64(album).Int32(0)) with { Header = 3 });
            frames.Add(
                TestCore.Push(elements[index], 55, new WireWriter().Int32(1).UInt64(data).Int32(0)) with { Header = 3 });
        }
        frames.Add(TestCore.PageEvent(293, page, elements));
        return [.. frames];
    }

    #endregion
}
