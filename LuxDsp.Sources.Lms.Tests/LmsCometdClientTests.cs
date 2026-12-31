// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text;
using System.Text.Json;

namespace LuxDsp.Sources.Lms.Tests;

/// <summary>
/// The Cometd client of LMS against a fake server: subscriptions, stream reading and reconnections
/// </summary>
public sealed class LmsCometdClientTests : IAsyncLifetime
{
    #region Constants

    /// <summary>
    /// The player Studio of the fixtures
    /// </summary>
    private const string Studio = "02:00:00:00:00:01";

    /// <summary>
    /// The player Cucina of the fixtures
    /// </summary>
    private const string Kitchen = "02:00:00:00:00:02";

    /// <summary>
    /// The tags of the followed players
    /// </summary>
    private const string Tags = "acdlKNtuxy";

    #endregion

    #region Static fields

    /// <summary>
    /// The longest wait for what a test expects
    /// </summary>
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(10);

    #endregion

    #region Fields

    /// <summary>
    /// The HTTP client of the client under test
    /// </summary>
    private readonly HttpClient _http = new HttpClient();

    /// <summary>
    /// Stops the client under test
    /// </summary>
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();

    /// <summary>
    /// The fake server
    /// </summary>
    private FakeLms _lms = null!;

    /// <summary>
    /// The run of the client under test
    /// </summary>
    private Task _run = Task.CompletedTask;

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the fake server
    /// </summary>
    public async Task InitializeAsync()
    {
        this._lms = await FakeLms.StartAsync(new Credentials("lux", "pässword"));
    }

    /// <summary>
    /// Stops the client under test, then the fake server
    /// </summary>
    public async Task DisposeAsync()
    {
        await this._stop.CancelAsync();
        await this._run;
        this._http.Dispose();
        await this._lms.DisposeAsync();
        this._stop.Dispose();
    }

    /// <summary>
    /// The client subscribes to its channels, the server status, the favorites and the players, and reads the stream
    /// as it arrives, even when the writes split the batches anywhere
    /// </summary>
    [Fact]
    public async Task SubscribesAndReadsTheStreamAsItArrives()
    {
        // Writes of 7 bytes split the batches anywhere, inside strings and inside the two bytes of 'à'
        FakeCometd cometd = new FakeCometd { WriteSize = 7 };
        LmsCometdClient client = this.Start(cometd, Studio);

        Assert.Equal(ControlState.Connected, (await NextAsync<LmsConnectionChanged>(client)).State);
        LmsServerStatus server = (await NextAsync<LmsServerStatusChanged>(client)).Status;
        Assert.Equal(new string[] { "Cucina", "Studio" }, server.Players!.Select(serverPlayer => serverPlayer.Name));
        LmsPlayerStatusChanged player = await NextAsync<LmsPlayerStatusChanged>(client);
        Assert.Equal(Studio, player.PlayerId);
        Assert.Equal(LmsPlayMode.Play, player.Status.Mode);
        Assert.Equal(35, player.Status.MixerVolume);
        Assert.Equal("Città Aperta", Assert.Single(player.Status.Playlist!).Artist);

        Assert.Equal(
            new Subscription[]
            {
                new Subscription("/meta/subscribe", "/00000001/**"),
                new Subscription("/00000001/slim/serverstatus", @"["""",[""serverstatus"",""0"",""100"",""subscribe:60""]]"),
                new Subscription("/00000001/slim/favorites", @"[""favorites"",[""changed""]]"),
                new Subscription($"/00000001/slim/playermode/{Kitchen}", PlayerModeRequest(Kitchen)),
                new Subscription($"/00000001/slim/playerstatus/{Studio}", PlayerStatusRequest(Studio)),
            },
            Subscriptions(cometd, "00000001"));
        Assert.Equal($"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes("lux:pässword"))}", cometd.Authorization);

        // Two batches in one write
        cometd.Push("00000001", "Cometd/favorites_event.json", "Cometd/serverstatus_event.json");
        await NextAsync<LmsFavoritesChanged>(client);
        await NextAsync<LmsServerStatusChanged>(client);
    }

    /// <summary>
    /// After a refused connect the client handshakes again and subscribes with the new client id only
    /// </summary>
    /// <param name="answer">The answer that refuses the first connect</param>
    [Theory]
    [MemberData(nameof(RefusedConnectAnswers))]
    public async Task HandshakesAgainAfterRefusedConnect(string answer)
    {
        FakeCometd cometd = new FakeCometd { FirstConnectAnswer = answer };
        LmsCometdClient client = this.Start(cometd, Studio);

        Assert.Equal(ControlState.Connected, (await NextAsync<LmsConnectionChanged>(client)).State);
        await NextAsync<LmsServerStatusChanged>(client);
        Assert.Equal(Studio, (await NextAsync<LmsPlayerStatusChanged>(client)).PlayerId);

        Assert.Equal(2, cometd.Handshakes);
        Assert.Empty(Subscriptions(cometd, "00000001"));
        Assert.Equal(
            new string[]
            {
                "/meta/subscribe", "/00000002/slim/serverstatus", "/00000002/slim/favorites", $"/00000002/slim/playermode/{Kitchen}",
                $"/00000002/slim/playerstatus/{Studio}",
            },
            Subscriptions(cometd, "00000002").Select(subscription => subscription.Response));
    }

    /// <summary>
    /// The players after one that went away are subscribed at once, and that one with the next server status that lists
    /// it
    /// </summary>
    [Fact]
    public async Task APlayerGoneLeavesTheOthersFollowed()
    {
        FakeCometd cometd = new FakeCometd();
        cometd.GonePlayers[Kitchen] = true;
        LmsCometdClient client = this.Start(cometd, Studio);
        await NextAsync<LmsConnectionChanged>(client);
        await NextAsync<LmsServerStatusChanged>(client);
        Assert.Equal(Studio, (await NextAsync<LmsPlayerStatusChanged>(client)).PlayerId);

        cometd.GonePlayers.Clear();
        cometd.Push("00000001", "Cometd/serverstatus_event.json");
        await NextAsync<LmsServerStatusChanged>(client);
        Assert.Equal(Kitchen, (await NextAsync<LmsPlayerModeChanged>(client)).PlayerId);
        Assert.Equal(1, cometd.Handshakes);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Starts a client of the fake server, answered by <paramref name="cometd"/>
    /// </summary>
    /// <param name="cometd">The Cometd interface of the fake server</param>
    /// <param name="followed">The player the client follows from the start, or <see langword="null"/> for none</param>
    /// <returns>The running client</returns>
    private LmsCometdClient Start(FakeCometd cometd, string? followed)
    {
        this._lms.Cometd = cometd.HandleAsync;
        LmsCometdClient client = new LmsCometdClient(this._lms.Server, this._http, NullLogger.Instance);
        if (followed is not null)
            client.Follow(followed, Tags);
        this._run = client.RunAsync(this._stop.Token);
        return client;
    }

    /// <summary>
    /// The next notification, past the modes of the players that are not followed when it is not one
    /// </summary>
    /// <typeparam name="T">The type of the notification expected</typeparam>
    /// <param name="client">The client that publishes the notifications</param>
    /// <returns>The notification</returns>
    private static async Task<T> NextAsync<T>(LmsCometdClient client) where T : LmsNotification
    {
        using CancellationTokenSource timeout = new CancellationTokenSource(s_patience);
        while (true)
        {
            LmsNotification notification = await client.Notifications.ReadAsync(timeout.Token);
            if (notification is not LmsPlayerModeChanged || typeof(T) == typeof(LmsPlayerModeChanged))
                return Assert.IsType<T>(notification);
        }
    }

    /// <summary>
    /// The subscriptions <paramref name="cometd"/> received with client id <paramref name="clientId"/>, as response
    /// channel and request, or <c>/meta/subscribe</c> and subscription for the channels of the client
    /// </summary>
    /// <param name="cometd">The Cometd interface of the fake server</param>
    /// <param name="clientId">The client id of the session</param>
    /// <returns>The subscriptions in the order they arrived</returns>
    private static List<Subscription> Subscriptions(FakeCometd cometd, string clientId)
    {
        return cometd.Subscriptions
            .Select(text => JsonDocument.Parse(text).RootElement)
            .Where(message => message.GetProperty("clientId").GetString() == clientId)
            .Select(message => message.TryGetProperty("data", out JsonElement data)
                ? new Subscription(data.GetProperty("response").GetString()!, data.GetProperty("request").GetRawText())
                : new Subscription(message.GetProperty("channel").GetString()!, message.GetProperty("subscription").GetString()!))
            .ToList();
    }

    /// <summary>
    /// The request of the subscription to the mode of a player, the status without tracks
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <returns>The request as JSON</returns>
    private static string PlayerModeRequest(string playerId)
    {
        return $@"[""{playerId}"",[""status"",""-"",""0"",""subscribe:0""]]";
    }

    /// <summary>
    /// The request of the subscription to the status of a followed player
    /// </summary>
    /// <param name="playerId">The player</param>
    /// <returns>The request as JSON</returns>
    private static string PlayerStatusRequest(string playerId)
    {
        return $@"[""{playerId}"",[""status"",""-"",""1"",""tags:{Tags}"",""subscribe:30""]]";
    }

    #endregion

    #region Properties

    /// <summary>
    /// Answers that refuse the first connect: an invalid client id as LMS sends it
    /// </summary>
    public static TheoryData<string> RefusedConnectAnswers => new TheoryData<string>
    {
        Fixture.Text("Cometd/invalid_client.json"),
    };

    #endregion

    #region Nested classes

    /// <summary>
    /// A subscription received by the fake server
    /// </summary>
    /// <param name="Response">The channel of the responses, or <c>/meta/subscribe</c></param>
    /// <param name="Request">The request as JSON, or the subscription of <c>/meta/subscribe</c></param>
    private sealed record Subscription(string Response, string Request);

    #endregion
}
