// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Transports.SlimProto;
using LuxHPA.RoonBroker;
using LuxHPA.RoonBroker.Protocol;
using LuxHPA.RoonBroker.Tests;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using System.Net;

namespace LuxDsp.Sources.Roon.Tests;

/// <summary>
/// A control connected to a Core on a loopback socket, with one player whose device owns the zone 32 and its queue 60
/// </summary>
internal sealed class ConnectedControl : IAsyncDisposable
{
    #region Constants

    /// <summary>
    /// The id of the player
    /// </summary>
    internal const string PlayerId = "player";

    #endregion

    #region Fields

    /// <summary>
    /// The Cores the control connects to, one after the other; without one more the Core is out of reach
    /// </summary>
    private readonly ConcurrentQueue<TestCore> _cores = new ConcurrentQueue<TestCore>();

    #endregion

    #region Constructor

    /// <summary>
    /// Connects a control to <paramref name="core"/>
    /// </summary>
    /// <param name="core">The Core</param>
    /// <param name="httpPort">The port of the images of the Core</param>
    private ConnectedControl(TestCore core, int httpPort)
    {
        this.Core = core;
        this._cores.Enqueue(core);
        this.Control = new RoonPlayerControl(
            "core",
            _ => this._cores.TryDequeue(out TestCore? next)
                ? Task.FromResult(new RoonConnection(
                    new RoonCoreInfo(IPAddress.Loopback, Guid.Empty, "Core", "1", httpPort), next.Session))
                : throw new IOException("no Core"),
            [0x3f, 1],
            SlimProtoTransport.Kind,
            player => new RoonSqueezeboxKey(player.Mac.ToArray()),
            this.SetDefaults,
            this.Records,
            NullLogger.Instance);
        this.Link = this.Attach();
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Disposes the control, then the Core
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        this.Link.Dispose();
        await this.Control.DisposeAsync();
        await this.Core.DisposeAsync();
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// Connects a control to a new Core and waits until the control lists the player
    /// </summary>
    /// <param name="httpPort">The port of the images of the Core</param>
    /// <returns>The control</returns>
    internal static async Task<ConnectedControl> StartAsync(int httpPort = 0) =>
        await StartAsync(await StartCoreAsync(), httpPort);

    /// <summary>
    /// Connects a control to <paramref name="core"/> and waits until the control lists the player
    /// </summary>
    /// <param name="core">The Core</param>
    /// <param name="httpPort">The port of the images of the Core</param>
    /// <returns>The control</returns>
    internal static async Task<ConnectedControl> StartAsync(TestCore core, int httpPort = 0)
    {
        ConnectedControl connected = new ConnectedControl(core, httpPort);
        await connected.PlayersAsync(1);
        return connected;
    }

    /// <summary>
    /// A Core with the profile of the control, the zone of the player and the items of
    /// <see cref="TestCore.PlaylistFixture"/>, which answers every call with no value until the test tells others
    /// </summary>
    /// <returns>The Core</returns>
    internal static async Task<TestCore> StartCoreAsync()
    {
        TestCore core = await TestCore.ConnectAsync("02:11:22:33:44:55");
        await core.PublishAsync(TestCore.PlaylistFixture.Frames());
        await core.PublishAsync(TestCore.QueueFixture.Frames(1));
        await core.PublishAsync(
            TestCore.Define(50, "Radio"),
            TestCore.Define(51, "Query<Sooloos.Broker.Api.PlaylistItem>"),
            TestCore.Define(52, "VirtualAlbumLiteQuery", new TestCore.MemberDefinition("Count", 0)),
            TestCore.Push(290, 50, new WireWriter().Int32(0)) with { Header = 3 },
            TestCore.Push(
                291, 51, new WireWriter().Int32(1).Int32(2).Int32(0).UInt64(211).UInt64(212)) with { Header = 3 },
            TestCore.Push(292, 52, new WireWriter().Int32(0)) with { Header = 3 });
        await core.HoldAsync(200, 201, 220, 230, 240, 250, 290, 291, 292);
        core.Responder = (_, signature) => Answer(signature, []);
        return core;
    }

    /// <summary>
    /// The reply to a call: the object of its method, by default no value
    /// </summary>
    /// <param name="signature">The signature of the method</param>
    /// <param name="answers">The ids of the objects, by method</param>
    /// <returns>The body of the reply</returns>
    internal static byte[] Answer(string signature, Dictionary<string, ulong> answers)
    {
        WireWriter reply = new WireWriter().String("Success");
        if (signature.Contains("ResultCallback<", StringComparison.Ordinal))
            reply.UInt64(answers.GetValueOrDefault(MethodOf(signature)));
        return reply.ToArray();
    }

    /// <summary>
    /// The name of a method in its signature
    /// </summary>
    /// <param name="signature">The signature</param>
    /// <returns>The name</returns>
    internal static string MethodOf(string signature) => signature.Split("::")[1].Split('(')[0];

    /// <summary>
    /// Answers the calls of some methods with objects of the Core
    /// </summary>
    /// <param name="answers">The ids of the objects, by method</param>
    internal void Answers(Dictionary<string, ulong> answers) =>
        this.Core.Responder = (_, signature) => Answer(signature, answers);

    /// <summary>
    /// Gives the control one more Core to connect to
    /// </summary>
    /// <param name="core">The Core</param>
    internal void Next(TestCore core) => this._cores.Enqueue(core);

    /// <summary>
    /// Attaches the player to the control
    /// </summary>
    /// <returns>The player in the control</returns>
    internal IPlayerLink Attach() => this.Control.Attach(
        new PlayerIdentity(PlayerId, "Player", new MacAddress([0x02, 0x11, 0x22, 0x33, 0x44, 0x55]), false));

    /// <summary>
    /// Waits until the control lists a number of players
    /// </summary>
    /// <param name="count">The number</param>
    internal async Task PlayersAsync(int count)
    {
        WatchedValue<IReadOnlyList<PlayerEntry>> players = this.Control.Players.Current;
        while (players.Value.Count != count)
        {
            await this.Control.Players.ChangedSince(players.Version).WaitAsync(TimeSpan.FromSeconds(5));
            players = this.Control.Players.Current;
        }
    }

    /// <summary>
    /// Waits until the Core got a number of calls of a method
    /// </summary>
    /// <param name="method">The name of the method</param>
    /// <param name="count">The number of calls</param>
    /// <returns>The arguments of the last one</returns>
    internal async Task<byte[]> CalledAsync(string method, int count)
    {
        TestCore.MethodCall[] calls;
        while ((calls = [.. this.Core.CallLog.Where(call => MethodOf(call.Signature) == method)]).Length < count)
            await this.Core.Session.PingAsync(this.Core.Token);
        return calls[count - 1].Arguments;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Counts the times the player got the defaults of its transport
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    private void SetDefaults(string playerId)
    {
        Assert.Equal(PlayerId, playerId);
        this.DefaultsSet++;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The control
    /// </summary>
    internal RoonPlayerControl Control { get; }

    /// <summary>
    /// The first Core of the control
    /// </summary>
    internal TestCore Core { get; }

    /// <summary>
    /// The player in the control
    /// </summary>
    internal IPlayerLink Link { get; }

    /// <summary>
    /// The devices the control recorded as set up
    /// </summary>
    internal MemoryDeviceRecords Records { get; } = new MemoryDeviceRecords();

    /// <summary>
    /// The times the control gave the player the defaults of its transport, before the enabling of its device
    /// </summary>
    internal int DefaultsSet { get; private set; }

    #endregion
}
