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

        Assert.Equal(LmsConnectionState.Connected, (await NextAsync<LmsConnectionChanged>(client)).State);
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

        Assert.Equal(LmsConnectionState.Connected, (await NextAsync<LmsConnectionChanged>(client)).State);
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
    /// After a broken stream the client reports the server unreachable, then connects and subscribes again
    /// </summary>
    [Fact]
    public async Task SubscribesAgainAfterNetworkError()
    {
        FakeCometd cometd = new FakeCometd();
        LmsCometdClient client = this.Start(cometd, Studio);
        Assert.Equal(LmsConnectionState.Connected, (await NextAsync<LmsConnectionChanged>(client)).State);
        await NextAsync<LmsServerStatusChanged>(client);
        await NextAsync<LmsPlayerStatusChanged>(client);

        cometd.AbortStream();

        Assert.Equal(LmsConnectionState.Unreachable, (await NextAsync<LmsConnectionChanged>(client)).State);
        Assert.Equal(LmsConnectionState.Connected, (await NextAsync<LmsConnectionChanged>(client)).State);
        await NextAsync<LmsServerStatusChanged>(client);
        Assert.Equal(Studio, (await NextAsync<LmsPlayerStatusChanged>(client)).PlayerId);
        Assert.Equal(2, cometd.Handshakes);
        Assert.Equal(Subscriptions(cometd, "00000001").Count, Subscriptions(cometd, "00000002").Count);
        Assert.Equal(PlayerStatusRequest(Studio), Subscriptions(cometd, "00000002")[4].Request);
    }

    /// <summary>
    /// The player that is no longer followed goes back to its mode only, and the newly followed one gets its status
    /// </summary>
    [Fact]
    public async Task UnfollowingOnePlayerAndFollowingAnotherMovesTheSubscription()
    {
        FakeCometd cometd = new FakeCometd();
        LmsCometdClient client = this.Start(cometd, Studio);
        Assert.Equal(LmsConnectionState.Connected, (await NextAsync<LmsConnectionChanged>(client)).State);
        await NextAsync<LmsServerStatusChanged>(client);
        await NextAsync<LmsPlayerStatusChanged>(client);

        client.Unfollow(Studio);
        client.Follow(Kitchen, Tags);

        Assert.Equal(Kitchen, (await NextAsync<LmsPlayerStatusChanged>(client)).PlayerId);
        await WaitForSubscriptionsAsync(cometd, "00000001", 7);
        List<Subscription> subscriptions = Subscriptions(cometd, "00000001");
        Assert.Equivalent(
            new Subscription[]
            {
                new Subscription($"/00000001/slim/playermode/{Studio}", PlayerModeRequest(Studio)),
                new Subscription($"/00000001/slim/playerstatus/{Kitchen}", PlayerStatusRequest(Kitchen)),
            },
            subscriptions.GetRange(5, subscriptions.Count - 5),
            strict: true);
    }

    /// <summary>
    /// Following a second player subscribes to its status and keeps the subscription of the first
    /// </summary>
    [Fact]
    public async Task FollowingASecondPlayerKeepsTheFirst()
    {
        FakeCometd cometd = new FakeCometd();
        LmsCometdClient client = this.Start(cometd, Studio);
        Assert.Equal(LmsConnectionState.Connected, (await NextAsync<LmsConnectionChanged>(client)).State);
        await NextAsync<LmsServerStatusChanged>(client);
        await NextAsync<LmsPlayerStatusChanged>(client);

        client.Follow(Kitchen, Tags);

        Assert.Equal(Kitchen, (await NextAsync<LmsPlayerStatusChanged>(client)).PlayerId);
        List<Subscription> subscriptions = Subscriptions(cometd, "00000001");
        Assert.Equal(
            new Subscription[] { new Subscription($"/00000001/slim/playerstatus/{Kitchen}", PlayerStatusRequest(Kitchen)) },
            subscriptions.GetRange(5, subscriptions.Count - 5));
    }

    /// <summary>
    /// A followed player missing from the server status gets no subscription
    /// </summary>
    [Fact]
    public async Task PlayerOutOfTheServerStatusIsNotSubscribed()
    {
        const string absent = "02:00:00:00:00:09";
        FakeCometd cometd = new FakeCometd();
        LmsCometdClient client = this.Start(cometd, absent);
        Assert.Equal(LmsConnectionState.Connected, (await NextAsync<LmsConnectionChanged>(client)).State);
        await NextAsync<LmsServerStatusChanged>(client);
        await Task.Delay(TimeSpan.FromMilliseconds(200));

        client.Follow(Studio, Tags);

        Assert.Equal(Studio, (await NextAsync<LmsPlayerStatusChanged>(client)).PlayerId);
        Assert.Equal(1, cometd.Handshakes);
        List<Subscription> subscriptions = Subscriptions(cometd, "00000001");
        Assert.Equal(
            new Subscription[]
            {
                new Subscription($"/00000001/slim/playermode/{Kitchen}", PlayerModeRequest(Kitchen)),
                new Subscription($"/00000001/slim/playermode/{Studio}", PlayerModeRequest(Studio)),
                new Subscription($"/00000001/slim/playerstatus/{Studio}", PlayerStatusRequest(Studio)),
            },
            subscriptions.GetRange(3, subscriptions.Count - 3));
    }

    /// <summary>
    /// A followed player that is not connected is subscribed once the server status lists it as connected
    /// </summary>
    [Fact]
    public async Task PlayerIsSubscribedOnceItConnects()
    {
        FakeCometd cometd = new FakeCometd();
        cometd.SetConnected(Kitchen, false);
        LmsCometdClient client = this.Start(cometd, Kitchen);
        Assert.Equal(LmsConnectionState.Connected, (await NextAsync<LmsConnectionChanged>(client)).State);
        Assert.False((await NextAsync<LmsServerStatusChanged>(client)).Status.Players!.Single(player => player.PlayerId == Kitchen).Connected);

        cometd.SetConnected(Kitchen, true);
        cometd.PushServerStatus("00000001");

        Assert.True((await NextAsync<LmsServerStatusChanged>(client)).Status.Players!.Single(player => player.PlayerId == Kitchen).Connected);
        Assert.Equal(Kitchen, (await NextAsync<LmsPlayerStatusChanged>(client)).PlayerId);
        Assert.Equal(1, cometd.Handshakes);
        List<Subscription> subscriptions = Subscriptions(cometd, "00000001");
        Assert.Equal(
            new Subscription[]
            {
                new Subscription($"/00000001/slim/playermode/{Studio}", PlayerModeRequest(Studio)),
                new Subscription($"/00000001/slim/playerstatus/{Kitchen}", PlayerStatusRequest(Kitchen)),
            },
            subscriptions.GetRange(3, subscriptions.Count - 3));
    }

    /// <summary>
    /// A refused player status is subscribed again at the next server status, not before
    /// </summary>
    [Fact]
    public async Task RefusedPlayerStatusWaitsForTheNextServerStatus()
    {
        FakeCometd cometd = new FakeCometd { ListedAsConnected = new HashSet<string> { Kitchen } };
        cometd.SetConnected(Kitchen, false);
        LmsCometdClient client = this.Start(cometd, Kitchen);
        Assert.Equal(LmsConnectionState.Connected, (await NextAsync<LmsConnectionChanged>(client)).State);
        await NextAsync<LmsServerStatusChanged>(client);

        await WaitForSubscriptionsAsync(cometd, "00000001", 5);
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        Assert.Equal(5, Subscriptions(cometd, "00000001").Count);

        cometd.PushServerStatus("00000001");
        await NextAsync<LmsServerStatusChanged>(client);
        await WaitForSubscriptionsAsync(cometd, "00000001", 6);

        Assert.Equal(1, cometd.Handshakes);
        Assert.Equal(PlayerStatusRequest(Kitchen), Subscriptions(cometd, "00000001")[5].Request);
    }

    /// <summary>
    /// A player that is not followed tells its mode, at the subscription and at each change
    /// </summary>
    [Fact]
    public async Task PlayerThatIsNotFollowedTellsItsMode()
    {
        FakeCometd cometd = new FakeCometd();
        LmsCometdClient client = this.Start(cometd, Studio);
        Assert.Equal(LmsConnectionState.Connected, (await NextAsync<LmsConnectionChanged>(client)).State);
        await NextAsync<LmsServerStatusChanged>(client);
        Assert.Equal(new LmsPlayerModeChanged(Kitchen, LmsPlayMode.Stop), await NextAsync<LmsPlayerModeChanged>(client));
        Assert.Equal(Studio, (await NextAsync<LmsPlayerStatusChanged>(client)).PlayerId);

        cometd.PushMode("00000001", Kitchen, "play");

        Assert.Equal(new LmsPlayerModeChanged(Kitchen, LmsPlayMode.Play), await NextAsync<LmsPlayerModeChanged>(client));
    }

    /// <summary>
    /// Credentials the server refuses are reported as the state of the connection
    /// </summary>
    [Fact]
    public async Task RefusedCredentialsAreReported()
    {
        this._lms.Cometd = context =>
        {
            context.Response.StatusCode = 401;
            return Task.CompletedTask;
        };
        LmsCometdClient client = new LmsCometdClient(this._lms.Server, this._http);
        this._run = client.RunAsync(this._stop.Token);

        Assert.Equal(LmsConnectionState.CredentialsRejected, (await NextAsync<LmsConnectionChanged>(client)).State);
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
        LmsCometdClient client = new LmsCometdClient(this._lms.Server, this._http);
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
    /// Waits until <paramref name="cometd"/> received <paramref name="count"/> subscriptions with <paramref name="clientId"/>
    /// </summary>
    /// <param name="cometd">The Cometd interface of the fake server</param>
    /// <param name="clientId">The client id of the session</param>
    /// <param name="count">The number of subscriptions</param>
    private static async Task WaitForSubscriptionsAsync(FakeCometd cometd, string clientId, int count)
    {
        using CancellationTokenSource timeout = new CancellationTokenSource(s_patience);
        while (Subscriptions(cometd, clientId).Count < count)
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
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
    /// Answers that refuse the first connect: an invalid client id as LMS sends it, an unknown client id without advice, a refusal with the advice to retry
    /// </summary>
    public static TheoryData<string> RefusedConnectAnswers => new TheoryData<string>
    {
        Fixture.Text("Cometd/invalid_client.json"),
        @"[{""channel"":""/meta/connect"",""successful"":false,""error"":""402::Unknown client""}]",
        @"[{""channel"":""/meta/connect"",""successful"":false,""error"":""busy"",""advice"":{""reconnect"":""retry""}}]",
    };

    #endregion

    #region Nested types

    /// <summary>
    /// A subscription received by the fake server
    /// </summary>
    /// <param name="Response">The channel of the responses, or <c>/meta/subscribe</c></param>
    /// <param name="Request">The request as JSON, or the subscription of <c>/meta/subscribe</c></param>
    private sealed record Subscription(string Response, string Request);

    #endregion
}
