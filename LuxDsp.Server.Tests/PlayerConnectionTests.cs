// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Engine;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Playback;
using LuxDsp.Engine.Players;
using LuxDsp.Server.Api;
using LuxDsp.Server.Configuration;
using LuxDsp.Server.Data;
using LuxDsp.Server.Logging;
using LuxDsp.Server.Security;
using LuxDsp.Sources;
using LuxHPA.Common.Database;
using LuxHPA.Protocol;
using LuxHPA.Web.Hosting;
using OtpNet;
using LogLevel = LuxHPA.Protocol.Messages.LogLevel;
using ServerLogLevel = LuxHPA.Api.ServerLogLevel;
using ServerLogLine = LuxHPA.Api.ServerLogLine;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading.Channels;
using LuxHPA.Protocol.Framing;
using LuxHPA.Protocol.Messages;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The WebSocket routes of the players through the trusted proxy, <c>::1</c> on a free loopback port: the upgrade needs
/// a session, the revocation of its device ends the connection, and a session outlives its connections for the grace
/// </summary>
[Collection(TrustedProxiesEnvironment.Name)]
public sealed class PlayerConnectionTests : IAsyncLifetime
{
    #region Constants

    /// <summary>
    /// The password of the remote access of the tests
    /// </summary>
    private const string Password = "correct horse";

    #endregion

    #region Fields

    /// <summary>
    /// The secret of the second factor of the tests
    /// </summary>
    private readonly byte[] _secret = RandomNumberGenerator.GetBytes(20);

    /// <summary>
    /// The sessions of the server
    /// </summary>
    private AuthService _auth = null!;

    /// <summary>
    /// The database of the server
    /// </summary>
    private SqliteDatabase _database = null!;

    /// <summary>
    /// The registry of the players
    /// </summary>
    private PlayerRegistry _registry = null!;

    /// <summary>
    /// The file of the database, deleted at the end
    /// </summary>
    private readonly TemporaryDatabase _file = new TemporaryDatabase();

    /// <summary>
    /// Stops the transport
    /// </summary>
    private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();

    /// <summary>
    /// The server
    /// </summary>
    private WebApplication _app = null!;

    /// <summary>
    /// The run of the transport, until <see cref="_shutdown"/>
    /// </summary>
    private Task _transport = null!;

    /// <summary>
    /// The address of the WebSocket routes through the trusted proxy, <c>ws://[::1]:port</c>
    /// </summary>
    private Uri _proxied = null!;

    /// <summary>
    /// The devices logged in by the test
    /// </summary>
    private int _logins;

    #endregion

    #region Public methods

    /// <summary>
    /// Starts a server with the origin of the requests, the sessions and the routes of the players, a heartbeat of
    /// 250 ms, a timeout of 1 s and a grace of 2 s
    /// </summary>
    public async Task InitializeAsync()
    {
        SqliteDatabase database = await this._file.OpenAsync();
        this._database = database;
        this._registry = new PlayerRegistry(database, () => null, NullLogger.Instance, _ => { });
        PlayerTransport transport = new PlayerTransport(this._registry, TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), NullLogger.Instance);
        SessionStore sessions = await SessionStore.LoadAsync(database);
        RemoteAccessStore remote = new RemoteAccessStore(database);
        await remote.SaveTotpAsync(this._secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30 - 1);
        await remote.ReplacePasswordAsync(PasswordHash.Create(Password), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        this._auth = await AuthService.CreateAsync(sessions, remote, NullLogger.Instance);
        StartupConfig config;
        Environment.SetEnvironmentVariable("LUXDSP_TRUSTED_PROXIES", "::1");
        try
        {
            config = StartupConfig.FromEnvironment();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LUXDSP_TRUSTED_PROXIES", null);
        }
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://[::1]:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(this._auth);
        builder.Services.AddSingleton(config);
        builder.Services.AddSingleton<LocalNetworks>();
        builder.Services.AddSingleton<CircuitSecret>();
        this._app = builder.Build();
        this._app.UseMiddleware<OriginGate>();
        this._app.UseWebSockets();
        PlayerConnectionEndpoints.Map(this._app, transport);
        await this._app.StartAsync();
        this._transport = transport.RunAsync(this._shutdown.Token);
        this._proxied = new UriBuilder(this._app.Urls.Single()) { Scheme = "ws" }.Uri;
    }

    /// <summary>
    /// Stops the transport and the server and deletes the database
    /// </summary>
    public async Task DisposeAsync()
    {
        await this._shutdown.CancelAsync();
        await this._transport;
        await this._app.DisposeAsync();
        this._shutdown.Dispose();
        this._file.Dispose();
    }

    /// <summary>
    /// Through the proxy, an upgrade without a session gets 401 on both routes
    /// </summary>
    [Fact]
    public async Task UpgradeThroughTheProxyNeedsASession()
    {
        foreach (string path in new[] { PlayerPaths.Control, PlayerPaths.Audio })
        {
            using ClientWebSocket socket = new ClientWebSocket();
            socket.Options.CollectHttpResponseDetails = true;
            await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(new Uri(this._proxied, path), CancellationToken.None));
            Assert.Equal(HttpStatusCode.Unauthorized, socket.HttpStatusCode);
        }
    }

    /// <summary>
    /// Through the proxy, a remote session opens the connection, and the revocation of its device ends it
    /// </summary>
    [Fact]
    public async Task TheRevocationOfTheDeviceEndsAProxiedConnection()
    {
        RemoteLogin login = await this._auth.LoginRemoteAsync(
            IPAddress.Loopback, new LuxHPA.Api.LoginRequest(Password, new Totp(this._secret).ComputeTotp()), "Phone");
        await using PlayerConnection control = await PlayerConnection.OpenAsync(
            this._proxied, PlayerPaths.Control, true, AuthService.SessionCookieValue(login.Session.Token));
        await control.SendAsync(Hello("player-proxied"));
        Assert.IsType<ControlMessage.Welcome>(await control.ReadAsync());

        await this._auth.RevokeDevicesAsync(login.Session.FamilyId);

        // An aborted connection fails the read; the timeout of the player would end it with a close instead
        Exception? ended = await Record.ExceptionAsync(async () =>
        {
            while (await control.ReadAsync() is not null)
            {
            }
        });
        Assert.NotNull(ended);
        Assert.IsNotType<TimeoutException>(ended);
    }

    /// <summary>
    /// A player gets its saved log level once its session is ready, and a new level saved while it is connected at once
    /// </summary>
    [Fact]
    public async Task TheSavedLogLevelReachesTheConnectedPlayer()
    {
        RemoteLogin login = await this._auth.LoginRemoteAsync(
            IPAddress.Loopback, new LuxHPA.Api.LoginRequest(Password, new Totp(this._secret).ComputeTotp()), "Phone");
        string cookie = AuthService.SessionCookieValue(login.Session.Token);
        await using PlayerConnection control = await PlayerConnection.OpenAsync(this._proxied, PlayerPaths.Control, true, cookie);
        await control.SendAsync(Hello("player-level"));
        ControlMessage.Welcome welcome = Assert.IsType<ControlMessage.Welcome>(await control.ReadAsync());
        await using PlayerConnection audio = await PlayerConnection.OpenAsync(this._proxied, PlayerPaths.Audio, false, cookie);
        await audio.SendAsync(new ControlMessage.AttachAudio { Session = welcome.Session, AudioToken = welcome.AudioToken });

        Assert.IsType<ControlMessage.SessionReady>(await control.ReadAsync());
        Assert.Equal(LogLevel.Info, Assert.IsType<ControlMessage.SetLogLevel>(await control.ReadAsync()).Level);

        Assert.True(await this._registry.SetLogLevelAsync("player-level", LogLevel.Debug, CancellationToken.None));
        Assert.Equal(LogLevel.Debug, Assert.IsType<ControlMessage.SetLogLevel>(await control.ReadAsync()).Level);
        Assert.Equal(LogLevel.Debug, await this._registry.LogLevelAsync("player-level", CancellationToken.None));
    }


    /// <summary>
    /// A player LuxDSP configures keeps the name LuxDSP gave it at every registration; a player that configures itself
    /// takes the name it declares
    /// </summary>
    [Fact]
    public async Task OnlyAPlayerThatConfiguresItselfNamesItself()
    {
        PlayerStore store = new PlayerStore(this._database);
        byte[] configured = new byte[6];
        byte[] self = new byte[6];
        Assert.Null(LuxHPA.Protocol.Identity.PlayerId.DerivePlayerMac("player-configured", configured));
        Assert.Null(LuxHPA.Protocol.Identity.PlayerId.DerivePlayerMac("player-self", self));

        Assert.Null((await store.RegisterAsync("player-configured", null, false, configured, CancellationToken.None))!.Name);
        Assert.True(await store.SaveOutputConfigAsync("player-configured", "Living room", new SavedOutput(StdoutOutput, null), CancellationToken.None));
        StoredPlayer named = (await store.RegisterAsync("player-configured", null, false, configured, CancellationToken.None))!;
        Assert.Equal("Living room", named.Name);
        Assert.Equal(StdoutOutput, named.Output?.Config);

        await store.RegisterAsync("player-self", "Phone", true, self, CancellationToken.None);
        Assert.Equal("Tablet", (await store.RegisterAsync("player-self", "Tablet", true, self, CancellationToken.None))!.Name);
    }

    /// <summary>
    /// The view of a player that is not connected names its saved device by the name it had when it was saved
    /// </summary>
    [Fact]
    public async Task TheViewNamesTheSavedDevice()
    {
        PlayerStore store = new PlayerStore(this._database);
        byte[] mac = new byte[6];
        Assert.Null(LuxHPA.Protocol.Identity.PlayerId.DerivePlayerMac("player-dac", mac));
        OutputConfig alsa = StdoutOutput with { Device = new DeviceRef { Backend = OutputBackend.Alsa, Id = "hw:CARD=DAC,DEV=0" } };

        await store.RegisterAsync("player-dac", null, false, mac, CancellationToken.None);
        Assert.True(await store.SaveOutputConfigAsync("player-dac", "Studio", new SavedOutput(alsa, "USB DAC"), CancellationToken.None));
        OutputView view = await new OutputConfigChecks(this._registry, NullLogger.Instance).ViewAsync("player-dac", CancellationToken.None);

        Assert.False(view.Connected);
        Assert.Equal("USB DAC", view.DeviceName);
    }

    /// <summary>
    /// The choices of a draft follow its access: shared access offers the rates and the DoP of shared access, exclusive
    /// access those of both
    /// </summary>
    [Fact]
    public async Task TheChoicesFollowTheAccessOfTheDraft()
    {
        string cookie = await this.LoginAsync();
        await using Session player = await this.OpenAsync(ServerHello("player-access"), cookie);
        Assert.IsType<ControlMessage.SetLogLevel>(await player.Control.ReadAsync());
        DeviceRef speakers = new DeviceRef { Backend = OutputBackend.CoreAudio, Id = "speakers" };
        OutputConfig shared = StdoutOutput with { Device = speakers, RatesHz = null };
        OutputConfigChecks checks = new OutputConfigChecks(this._registry, NullLogger.Instance);

        Task<OutputView> check = checks.CheckAsync("player-access", "Desk", shared, CancellationToken.None);
        await AnswerDevicesAsync(
            player,
            new ListedDevice { Backend = OutputBackend.CoreAudio, Id = "speakers", Name = "Speakers", Mixers = [] });
        ControlMessage.QueryDevice query = Assert.IsType<ControlMessage.QueryDevice>(await player.Control.ReadAsync());
        await player.Control.SendAsync(new ControlMessage.DeviceQueried
        {
            Session = query.Session,
            RequestId = query.RequestId,
            Device = speakers,
            HardwareVolume = false,
            Capabilities = new DeviceCapabilities
            {
                Pcm =
                [
                    new PcmSupport { Sample = DeviceSample.S32Le, Access = DeviceAccess.Shared, RatesHz = [48_000] },
                    new PcmSupport { Sample = DeviceSample.S32Le, Access = DeviceAccess.Exclusive, RatesHz = [44_100, 48_000, 176_400] },
                ],
                NativeDsd = [],
                Dop = [new DopSupport { Carrier = DeviceSample.S32Le, Access = DeviceAccess.Exclusive, BitRatesHz = [2_822_400] }],
            },
        });

        OutputChoices sharedChoices = (await check).Choices!;
        Assert.Equal([48_000u], sharedChoices.RatesHz);
        Assert.Empty(sharedChoices.Dsd);
        Assert.True(sharedChoices.Exclusive);
        OutputChoices exclusiveChoices = (await checks.CheckAsync(
            "player-access", "Desk", shared with { Access = DeviceAccess.Exclusive }, CancellationToken.None)).Choices!;
        Assert.Equal([44_100u, 48_000u, 176_400u], exclusiveChoices.RatesHz);
        Assert.Equal([DsdChoice.Dop], exclusiveChoices.Dsd);
    }

    /// <summary>
    /// A device the player lists but cannot read is an issue of the device, with no choices from it, and the next check
    /// reads it again: another program may have left it
    /// </summary>
    [Fact]
    public async Task ADeviceThePlayerCannotReadIsAnIssue()
    {
        string cookie = await this.LoginAsync();
        await using Session player = await this.OpenAsync(ServerHello("player-unreadable"), cookie);
        Assert.IsType<ControlMessage.SetLogLevel>(await player.Control.ReadAsync());
        DeviceRef speakers = new DeviceRef { Backend = OutputBackend.CoreAudio, Id = "speakers" };
        OutputConfig draft = StdoutOutput with { Device = speakers, RatesHz = null };
        OutputConfigChecks checks = new OutputConfigChecks(this._registry, NullLogger.Instance);

        Task<OutputView> check = checks.CheckAsync("player-unreadable", "Desk", draft, CancellationToken.None);
        await AnswerDevicesAsync(
            player,
            new ListedDevice { Backend = OutputBackend.CoreAudio, Id = "speakers", Name = "Speakers", Mixers = [] });
        ControlMessage.QueryDevice query = Assert.IsType<ControlMessage.QueryDevice>(await player.Control.ReadAsync());
        await player.Control.SendAsync(new ControlMessage.DeviceQueried
        {
            Session = query.Session, RequestId = query.RequestId, Device = speakers, HardwareVolume = false, Error = "CoreAudio: OSStatus -1",
        });

        OutputView view = await check;
        Assert.Equal([new OutputIssue(OutputIssueCode.DeviceUnreadable, OutputField.Device)], view.Issues);
        Assert.Empty(view.Choices!.RatesHz);

        check = checks.CheckAsync("player-unreadable", "Desk", draft, CancellationToken.None);
        query = Assert.IsType<ControlMessage.QueryDevice>(await player.Control.ReadAsync());
        await player.Control.SendAsync(new ControlMessage.DeviceQueried
        {
            Session = query.Session,
            RequestId = query.RequestId,
            Device = speakers,
            HardwareVolume = false,
            Capabilities = new DeviceCapabilities
            {
                Pcm = [new PcmSupport { Sample = DeviceSample.S32Le, RatesHz = [48_000] }], NativeDsd = [], Dop = [],
            },
        });
        Assert.Empty((await check).Issues);
    }

    /// <summary>
    /// The check of a draft on another device keeps the name of the saved device, which the player no longer lists
    /// </summary>
    [Fact]
    public async Task ADraftOnAnotherDeviceKeepsTheNameOfTheSavedDevice()
    {
        DeviceRef dac = new DeviceRef { Backend = OutputBackend.CoreAudio, Id = "dac" };
        DeviceRef speakers = new DeviceRef { Backend = OutputBackend.CoreAudio, Id = "speakers" };
        string cookie = await this.LoginAsync();
        await using Session player = await this.OpenAsync(ServerHello("player-moved"), cookie);
        Assert.IsType<ControlMessage.SetLogLevel>(await player.Control.ReadAsync());
        Assert.True(await new PlayerStore(this._database).SaveOutputConfigAsync(
            "player-moved", "Desk", new SavedOutput(StdoutOutput with { Device = dac }, "USB DAC"), CancellationToken.None));

        Task<OutputView> check = new OutputConfigChecks(this._registry, NullLogger.Instance)
            .CheckAsync("player-moved", "Desk", StdoutOutput with { Device = speakers }, CancellationToken.None);
        await AnswerDevicesAsync(
            player,
            new ListedDevice { Backend = OutputBackend.CoreAudio, Id = "speakers", Name = "Speakers", Mixers = [] });
        await AnswerUnreadAsync(player, speakers);

        Assert.Equal("USB DAC", (await check).DeviceName);
    }

    /// <summary>
    /// A player LuxDSP configures reaches the music servers once it applied its configuration and declared its formats
    /// and its information; a missing device takes it away until the player declares it again, and a configuration it
    /// rejects at the start of a session leaves it to configure with the code of the player
    /// </summary>
    [Fact]
    public async Task AConfiguredPlayerPlaysOnceItAppliesItsConfiguration()
    {
        string cookie = await this.LoginAsync();
        await using Session first = await this.OpenAsync(ServerHello("player-server"), cookie);
        Assert.IsType<ControlMessage.SetLogLevel>(await first.Control.ReadAsync());
        Assert.Equal(PlayerState.ToActivate, (await this._registry.OutputContextAsync("player-server", CancellationToken.None))!.State);
        Assert.Null(this.Active("player-server"));

        Task<ControlMessage.OutputConfigApplied> apply =
            this._registry.ApplyOutputAsync("player-server", "Living room", new SavedOutput(StdoutOutput, null), CancellationToken.None);
        ControlMessage.SetOutputConfig sent = Assert.IsType<ControlMessage.SetOutputConfig>(await first.Control.ReadAsync());
        Assert.Equal(StdoutOutput, sent.Config);
        await first.Control.SendAsync(Applied(sent, ConfigResult.Applied));
        Assert.Equal(ConfigResult.Applied, (await apply).Result);
        await first.Control.SendAsync(new ControlMessage.CapabilitiesChanged { Session = sent.Session, Capabilities = Hello("formats").Capabilities! });
        Assert.Null(this.Active("player-server"));
        await first.Control.SendAsync(new ControlMessage.PlayerInfoChanged { Session = sent.Session, Info = Hello("info").Info });
        await WaitForAsync(() => Task.FromResult(this.Active("player-server") is not null));
        Assert.Equal("Living room", this.Active("player-server")!.Identity.Name);

        await first.Control.SendAsync(new ControlMessage.DeviceAbsent { Session = sent.Session, Device = new DeviceRef { Backend = OutputBackend.Alsa } });
        await WaitForAsync(() => Task.FromResult(this.Active("player-server") is null));
        OutputContext absent = (await this._registry.OutputContextAsync("player-server", CancellationToken.None))!;
        Assert.Equal(PlayerState.ToConfigure, absent.State);
        Assert.Equal(StateReasonKind.DeviceNotFound, absent.Reason?.Kind);
        await DeclareAsync(first);
        await WaitForAsync(() => Task.FromResult(this.Active("player-server") is not null));

        // A new session gets the saved configuration before its log level
        await using Session second = await this.OpenAsync(ServerHello("player-server"), cookie);
        ControlMessage.SetOutputConfig saved = Assert.IsType<ControlMessage.SetOutputConfig>(await second.Control.ReadAsync());
        Assert.Equal(StdoutOutput, saved.Config);
        Assert.IsType<ControlMessage.SetLogLevel>(await second.Control.ReadAsync());
        await second.Control.SendAsync(Applied(saved, ConfigResult.Rejected) with { Code = ConfigError.NoFormats, Message = "no formats" });
        await WaitForAsync(async () => await this.StateAsync("player-server") == PlayerState.ToConfigure);
        Assert.Equal(
            new StateReason(StateReasonKind.Rejected, ConfigError.NoFormats, "no formats"),
            (await this._registry.OutputContextAsync("player-server", CancellationToken.None))!.Reason);
        Assert.Null(this.Active("player-server"));
    }

    /// <summary>
    /// A player LuxDSP configures resumes its session without declaring its formats again: it keeps those it declared
    /// and plays on
    /// </summary>
    [Fact]
    public async Task AResumedConfiguredPlayerKeepsItsFormats()
    {
        string cookie = await this.LoginAsync();
        await using (Session first = await this.OpenAsync(ServerHello("player-kept"), cookie))
        {
            Assert.IsType<ControlMessage.SetLogLevel>(await first.Control.ReadAsync());
            Task<ControlMessage.OutputConfigApplied> apply =
                this._registry.ApplyOutputAsync("player-kept", "Study", new SavedOutput(StdoutOutput, null), CancellationToken.None);
            ControlMessage.SetOutputConfig sent = Assert.IsType<ControlMessage.SetOutputConfig>(await first.Control.ReadAsync());
            await first.Control.SendAsync(Applied(sent, ConfigResult.Applied));
            await apply;
            await DeclareAsync(first);
            await WaitForAsync(() => Task.FromResult(this.Active("player-kept") is not null));

            await using Session resumed =
                await this.OpenAsync(ServerHello("player-kept") with { Resume = NoEpoch(first) }, cookie);
            Assert.True(resumed.Welcome.Resumed);
            Assert.IsType<ControlMessage.SetLogLevel>(await resumed.Control.ReadAsync());
            ActivePlayer active = this.Active("player-kept")!;
            await PrepareAsync(resumed, active.Handle, new WireU64(1));
        }
    }

    /// <summary>
    /// A player that loses its connections before it answers its saved configuration gets the configuration again when
    /// it resumes, also when it already declares an output: the output may be the one of an earlier configuration
    /// </summary>
    [Fact]
    public async Task AResumedPlayerGetsTheConfigurationItDidNotAnswer()
    {
        string cookie = await this.LoginAsync();
        SessionResume resume = await this.LoseWhileApplyingAsync("player-unanswered", cookie, false);

        await using Session resumed = await this.OpenAsync(DeclaringHello("player-unanswered", resume), cookie);
        Assert.True(resumed.Welcome.Resumed);
        ControlMessage.SetOutputConfig again =
            Assert.IsType<ControlMessage.SetOutputConfig>(await resumed.Control.ReadAsync());
        Assert.Equal(StdoutOutput, again.Config);
        Assert.Null(this.Active("player-unanswered"));
        await resumed.Control.SendAsync(Applied(again, ConfigResult.Applied));
        await DeclareAsync(resumed);
        await WaitForAsync(() => Task.FromResult(this.Active("player-unanswered") is not null));
    }

    /// <summary>
    /// A player that applied its configuration and lost its connections before it declared its output becomes active
    /// with what it declares when it resumes
    /// </summary>
    [Fact]
    public async Task AResumedPlayerDeclaresTheOutputItApplied()
    {
        string cookie = await this.LoginAsync();
        SessionResume resume = await this.LoseWhileApplyingAsync("player-undeclared", cookie, true);

        await using Session resumed = await this.OpenAsync(DeclaringHello("player-undeclared", resume), cookie);
        Assert.True(resumed.Welcome.Resumed);
        Assert.IsType<ControlMessage.SetLogLevel>(await resumed.Control.ReadAsync());
        await WaitForAsync(() => Task.FromResult(this.Active("player-undeclared") is not null));
    }

    /// <summary>
    /// A player whose device came back while its connections were down becomes active when it resumes; one that
    /// rejected its configuration stays to configure
    /// </summary>
    /// <param name="result">What the player did with its configuration</param>
    /// <param name="active">Whether the player is active once it resumes</param>
    [Theory]
    [InlineData(ConfigResult.DeviceAbsent, true)]
    [InlineData(ConfigResult.Rejected, false)]
    public async Task AResumedPlayerToConfigureDeclaresItsDevice(ConfigResult result, bool active)
    {
        string cookie = await this.LoginAsync();
        await this.SaveStdoutAsync("player-back", cookie);
        Session player = await this.OpenAsync(ServerHello("player-back"), cookie);
        ControlMessage.SetOutputConfig saved =
            Assert.IsType<ControlMessage.SetOutputConfig>(await player.Control.ReadAsync());
        await player.Control.SendAsync(result == ConfigResult.Rejected
            ? Applied(saved, result) with { Code = ConfigError.NoFormats, Message = "no formats" }
            : Applied(saved, result));
        await WaitForAsync(async () => await this.StateAsync("player-back") == PlayerState.ToConfigure);
        await player.DisposeAsync();

        await using Session resumed = await this.OpenAsync(DeclaringHello("player-back", NoEpoch(player)), cookie);
        Assert.True(resumed.Welcome.Resumed);
        Assert.IsType<ControlMessage.SetLogLevel>(await resumed.Control.ReadAsync());
        Assert.Equal(active ? PlayerState.Active : PlayerState.ToConfigure, await this.StateAsync("player-back"));
    }

    /// <summary>
    /// A configuration that differs from the saved one only in how it is written is the saved one: the player gets
    /// nothing, and rates written twice are saved once
    /// </summary>
    [Fact]
    public async Task AConfigurationWrittenAnotherWayIsTheSavedOne()
    {
        string cookie = await this.LoginAsync();
        await using Session player = await this.OpenAsync(ServerHello("player-written"), cookie);
        Assert.IsType<ControlMessage.SetLogLevel>(await player.Control.ReadAsync());
        OutputConfigChecks checks = new OutputConfigChecks(this._registry, NullLogger.Instance);
        OutputConfig written = StdoutOutput with
        {
            RatesHz = ValueList.Create<uint>([96_000, 48_000, 96_000]), Io = OutputIo.Auto,
        };
        OutputConfig kept = StdoutOutput with { RatesHz = ValueList.Create<uint>([48_000, 96_000]) };

        Task<OutputView> first = checks.SaveAsync("player-written", "Attic", written, CancellationToken.None);
        await AnswerDevicesAsync(player);
        ControlMessage.SetOutputConfig sent =
            Assert.IsType<ControlMessage.SetOutputConfig>(await player.Control.ReadAsync());
        Assert.Equal(kept, sent.Config);
        await player.Control.SendAsync(Applied(sent, ConfigResult.Applied));
        Assert.Equal(kept, (await first).Config);

        Assert.Equal(kept, (await checks.SaveAsync("player-written", "Loft", written, CancellationToken.None)).Config);
        OutputContext context = (await this._registry.OutputContextAsync("player-written", CancellationToken.None))!;
        Assert.Equal((kept, "Loft"), (context.Output!.Config, context.Name));
    }

    /// <summary>
    /// WASAPI writes 24 bits in 32 with exclusive access only
    /// </summary>
    /// <param name="access">The access</param>
    /// <param name="sample">The PCM sample</param>
    /// <param name="refused">Whether the configuration has the issue</param>
    [Theory]
    [InlineData(DeviceAccess.Shared, DeviceSample.S24In32Le, true)]
    [InlineData(DeviceAccess.Exclusive, DeviceSample.S24In32Le, false)]
    [InlineData(DeviceAccess.Shared, DeviceSample.S32Le, false)]
    public async Task WasapiWrites24In32WithExclusiveAccessOnly(DeviceAccess access, DeviceSample sample, bool refused)
    {
        string cookie = await this.LoginAsync();
        await using Session player = await this.OpenAsync(ServerHello("player-wasapi"), cookie);
        Assert.IsType<ControlMessage.SetLogLevel>(await player.Control.ReadAsync());
        DeviceRef device = new DeviceRef { Backend = OutputBackend.Wasapi, Id = "dac" };

        OutputConfig config = StdoutOutput with { Device = device, Access = access, PcmSample = sample };
        Task<OutputView> check = new OutputConfigChecks(this._registry, NullLogger.Instance)
            .CheckAsync("player-wasapi", "Desk", config, CancellationToken.None);
        await AnswerDevicesAsync(
            player, new ListedDevice { Backend = OutputBackend.Wasapi, Id = "dac", Name = "DAC", Mixers = [] });
        await AnswerUnreadAsync(player, device);

        IEnumerable<OutputIssue> issues = (await check).Issues.Where(issue => issue.Field == OutputField.Access);
        Assert.Equal(
            refused ? [new OutputIssue(OutputIssueCode.SampleNeedsExclusive, OutputField.Access)] : [],
            issues);
    }

    /// <summary>
    /// Another player registers while a change of output waits for the answer of its player
    /// </summary>
    [Fact]
    public async Task AnotherPlayerRegistersWhileAChangeWaits()
    {
        string cookie = await this.LoginAsync();
        await using Session slow = await this.OpenAsync(ServerHello("player-slow"), cookie);
        Assert.IsType<ControlMessage.SetLogLevel>(await slow.Control.ReadAsync());
        Task<ControlMessage.OutputConfigApplied> apply =
            this._registry.ApplyOutputAsync("player-slow", "Garage", new SavedOutput(StdoutOutput, null), CancellationToken.None);
        ControlMessage.SetOutputConfig sent = Assert.IsType<ControlMessage.SetOutputConfig>(await slow.Control.ReadAsync());

        await using Session other = await this.ConnectAsync("player-other", cookie, null).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(apply.IsCompleted);

        await slow.Control.SendAsync(Applied(sent, ConfigResult.Applied));
        Assert.Equal(ConfigResult.Applied, (await apply).Result);
    }

    /// <summary>
    /// A request to a player that leaves before it answers fails at once, without waiting for its timeout
    /// </summary>
    [Fact]
    public async Task ARequestFailsWhenThePlayerLeaves()
    {
        string cookie = await this.LoginAsync();
        Session player = await this.OpenAsync(ServerHello("player-leaving"), cookie);
        Assert.IsType<ControlMessage.SetLogLevel>(await player.Control.ReadAsync());

        Task<ControlMessage.Devices> request = this._registry.RequestAsync<ControlMessage.Devices>(
            "player-leaving",
            (session, id) => new ControlMessage.ListDevices { Session = session, RequestId = id },
            CancellationToken.None);
        Assert.IsType<ControlMessage.ListDevices>(await player.Control.ReadAsync());
        await player.DisposeAsync();

        EngineError error = await Assert.ThrowsAsync<EngineError>(() => request.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("player_disconnected", error.Code);
    }

    /// <summary>
    /// A player that loses its connections keeps its session for the grace, and loses it once the grace is over
    /// </summary>
    [Fact]
    public async Task TheSessionOfALostPlayerEndsWithTheGrace()
    {
        string cookie = await this.LoginAsync();
        Session player = await this.ConnectAsync("player-grace", cookie, null);
        ulong generation = this.Active("player-grace")!.Generation;
        await player.DisposeAsync();

        await Task.Delay(TimeSpan.FromMilliseconds(500));
        Assert.Equal(generation, this.Active("player-grace")?.Generation);
        Assert.False(this.Active("player-grace")!.Handle.IsDisconnected);
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.Null(this.Active("player-grace"));
    }

    /// <summary>
    /// A connection that breaks before its first message ends as a lost one: the refusal it can no longer take is not a
    /// crash of the server
    /// </summary>
    [Fact]
    public async Task AConnectionBrokenInItsHandshakeEndsAsLost()
    {
        ServerLog log = ServerLog.Install(null);
        PlayerTransport transport = new PlayerTransport(
            this._registry, TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2),
            log.CreateLogger(typeof(PlayerTransport).FullName!));
        // The stream ends without the close of the WebSocket
        WebSocket broken = WebSocket.CreateFromStream(new MemoryStream(), new WebSocketCreationOptions { IsServer = true });

        await transport.ServeAsync(false, "phone", "home", () => Task.FromResult(broken), CancellationToken.None);

        ServerLogLine ended = Assert.Single(log.Lines(0, 200, ServerLogLevel.Debug, null, false).Lines);
        Assert.Equal(ServerLogLevel.Warn, ended.Level);
    }

    /// <summary>
    /// A player that leaves ends its session at once, on whichever connection it says so
    /// </summary>
    /// <param name="control">The player leaves on its control connection, otherwise on its audio one</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSessionOfAPlayerThatLeavesEndsAtOnce(bool control)
    {
        string cookie = await this.LoginAsync();
        await using Session player = await this.ConnectAsync("player-leaves", cookie, null);
        await (control ? player.Control : player.Audio).LeaveAsync();

        // Well within the grace of 2 s
        await WaitForAsync(() => Task.FromResult(this.Active("player-leaves") is null))
            .WaitAsync(TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// A player that connects again while its session is live takes it over: without a resume a new session opens,
    /// with the resume token the same session goes on. Another device with the same id is refused
    /// </summary>
    [Fact]
    public async Task TheSamePlayerTakesItsSessionOver()
    {
        string cookie = await this.LoginAsync();
        await using Session first = await this.ConnectAsync("player-takeover", cookie, null);
        await using Session second = await this.ConnectAsync("player-takeover", cookie, null);
        Assert.False(second.Welcome.Resumed);
        Assert.NotEqual(first.Welcome.Session, second.Welcome.Session);
        Assert.Null(await first.Control.ReadAsync());

        await using Session third = await this.ConnectAsync("player-takeover", cookie, NoEpoch(second));
        Assert.True(third.Welcome.Resumed);
        Assert.Equal(second.Welcome.Session, third.Welcome.Session);
        Assert.Equal(second.Welcome.ResumeToken, third.Welcome.ResumeToken);
        Assert.Null(await second.Control.ReadAsync());

        await using PlayerConnection other = await PlayerConnection.OpenAsync(this._proxied, PlayerPaths.Control, true, await this.LoginAsync());
        await other.SendAsync(Hello("player-takeover"));
        Assert.Equal(RejectCode.DuplicatePlayerId, Assert.IsType<ControlMessage.Reject>(await other.ReadAsync()).Code);
    }

    /// <summary>
    /// A player that resumes gets the blocks again from the first it did not receive, those the server sent while it
    /// was away included, and its <c>Prepared</c> sent again is taken as the same
    /// </summary>
    [Fact]
    public async Task AResumedPlayerGetsTheBlocksFromTheFirstItMissed()
    {
        string cookie = await this.LoginAsync();
        Session player = await this.ConnectAsync("player-resume", cookie, null);
        PlayerHandle handle = this.Active("player-resume")!.Handle;
        WireU64 epoch = handle.NextEpoch();
        ControlMessage.Prepared prepared = await PrepareAsync(player, handle, epoch);
        for (ulong sequence = 0; sequence < 4; sequence++)
            await SendBlockAsync(handle, epoch, sequence);
        for (ulong sequence = 0; sequence < 4; sequence++)
            Assert.Equal(sequence, (await player.Audio.ReadFrameAsync())!.Value.AudioHeader.Sequence.Value);
        await player.DisposeAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        await SendBlockAsync(handle, epoch, 4);

        SessionResume resume = new SessionResume { Token = player.Welcome.ResumeToken, Epoch = epoch, NextSequence = 2, TotalGrantedBytes = Window };
        await using Session resumed = await this.ConnectAsync("player-resume", cookie, resume);
        Assert.True(resumed.Welcome.Resumed);
        for (ulong sequence = 2; sequence < 5; sequence++)
        {
            DecodedFrame frame = (await resumed.Audio.ReadFrameAsync())!.Value;
            Assert.Equal(sequence, frame.AudioHeader.Sequence.Value);
            Assert.Equal(sequence * BlockUnits, frame.AudioHeader.Position.Value);
            Assert.Equal((byte)sequence, frame.AudioData.FirstSpan[0]);
        }
        await resumed.Control.SendAsync(prepared);
        await SendBlockAsync(handle, epoch, 5);
        Assert.Equal(5UL, (await resumed.Audio.ReadFrameAsync())!.Value.AudioHeader.Sequence.Value);
        Assert.False(handle.IsDisconnected);
    }

    /// <summary>
    /// The commands of a suspended session change its state, and the resumed player gets the state they left: the
    /// pause and the volume of its epoch, then the stop of an epoch ended meanwhile. A timed resume of the suspension
    /// applies at once
    /// </summary>
    [Fact]
    public async Task TheResumedPlayerGetsTheStateTheCommandsLeft()
    {
        string cookie = await this.LoginAsync();
        Session player = await this.ConnectAsync("player-commands", cookie, null);
        PlayerHandle handle = this.Active("player-commands")!.Handle;
        WireU64 epoch = handle.NextEpoch();
        ControlMessage.Prepared prepared = await PrepareAsync(player, handle, epoch);
        // As the player does at each resume with an open epoch, before it reads what the server states again
        ControlMessage[] declared =
        [
            prepared,
            new ControlMessage.Credit { Session = prepared.Session, Epoch = epoch, TotalGrantedBytes = new WireU64(Window) },
            new ControlMessage.PlaybackStatus
            {
                Session = prepared.Session, Epoch = epoch, State = PlaybackState.Playing, Position = new WireU64(0),
                PositionQuality = PositionQuality.Unavailable, BufferedUnits = new WireU64(0), TotalConsumedBytes = new WireU64(0),
                Underruns = new WireU64(0), PlayerJiffies = 0, ObservedJiffies = 0,
            },
        ];
        handle.Start(epoch);
        Assert.IsType<ControlMessage.Start>(await player.Control.ReadAsync());
        await player.DisposeAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(200));

        PlayerEvents events = handle.Subscribe();
        WireU64 timed = handle.ResumeAt(epoch, 1000);
        ControlMessage.ControlResult result = Assert.IsType<ControlMessage.ControlResult>(await events.RecvAsync(CancellationToken.None));
        Assert.Equal((timed, ControlPhase.Applied), (result.CommandId, result.Phase));
        handle.Pause(epoch);
        handle.Volume(epoch, 1 << 15, 1 << 15, 50, false, false);

        SessionResume resume = AtTheStart(player, epoch);
        Session resumed = await this.ConnectAsync("player-commands", cookie, resume);
        foreach (ControlMessage message in declared)
            await resumed.Control.SendAsync(message);
        Assert.IsType<ControlMessage.Pause>(await resumed.Control.ReadAsync());
        Assert.Equal(50, Assert.IsType<ControlMessage.Volume>(await resumed.Control.ReadAsync()).NeutralVolume);
        await resumed.DisposeAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(200));

        handle.Stop(epoch);
        resume = resume with { Token = resumed.Welcome.ResumeToken };
        await using Session stopped = await this.ConnectAsync("player-commands", cookie, resume);
        foreach (ControlMessage message in declared)
            await stopped.Control.SendAsync(message);
        Assert.Equal(epoch, Assert.IsType<ControlMessage.Stop>(await stopped.Control.ReadAsync()).Epoch);
        // What the player declared again for the epoch the server stops is dropped: the session stays
        await stopped.Control.SendAsync(new ControlMessage.Stopped { Session = prepared.Session, Epoch = epoch, Position = new WireU64(0) });
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        Assert.NotNull(this.Active("player-commands"));
    }

    /// <summary>
    /// A player that lost its connections after it prepared its epoch, and before the first credit or the first block,
    /// misses no block: it resumes, and the epoch goes on
    /// </summary>
    /// <param name="credited">Whether the first credit reached the server</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APlayerResumesBeforeTheFirstBlock(bool credited)
    {
        string cookie = await this.LoginAsync();
        Session player = await this.ConnectAsync("player-first", cookie, null);
        PlayerHandle handle = this.Active("player-first")!.Handle;
        WireU64 epoch = handle.NextEpoch();
        await PrepareAsync(player, handle, epoch, credited);
        await player.DisposeAsync();

        SessionResume resume = AtTheStart(player, epoch);
        Session resumed = await this.ConnectAsync("player-first", cookie, resume);
        Assert.True(resumed.Welcome.Resumed);
        await SendBlockAsync(handle, epoch, 0);
        Assert.Equal(0UL, (await resumed.Audio.ReadFrameAsync())!.Value.AudioHeader.Sequence.Value);
        await resumed.DisposeAsync();

        // The blocks sent on the credit of the resume are kept for the next one
        resume = resume with { Token = resumed.Welcome.ResumeToken };
        await using Session again = await this.ConnectAsync("player-first", cookie, resume);
        Assert.True(again.Welcome.Resumed);
        Assert.Equal(0UL, (await again.Audio.ReadFrameAsync())!.Value.AudioHeader.Sequence.Value);
    }

    /// <summary>
    /// The resumed player learns whether its levels go back to the music server, also when that changed while it was
    /// away and it has no epoch
    /// </summary>
    [Fact]
    public async Task TheResumedPlayerLearnsWhetherItsVolumeReturns()
    {
        string cookie = await this.LoginAsync();
        Session player = await this.ConnectAsync("player-returns", cookie, null);
        PlayerHandle handle = this.Active("player-returns")!.Handle;
        handle.MusicServerVolume(true, new MusicServer().VolumeCurve);
        Assert.True(Assert.IsType<ControlMessage.MusicServerVolume>(await player.Control.ReadAsync()).Returns);
        await player.DisposeAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        handle.MusicServerVolume(false, new MusicServer().VolumeCurve);

        await using Session resumed = await this.ConnectAsync("player-returns", cookie, NoEpoch(player));
        Assert.False(Assert.IsType<ControlMessage.MusicServerVolume>(await resumed.Control.ReadAsync()).Returns);
    }

    /// <summary>
    /// The timed commands a player has not answered when it loses its connections end at once, as those sent while it
    /// is away; a command it reported applied has nothing more to tell
    /// </summary>
    [Fact]
    public async Task TheCommandsALostPlayerDidNotAnswerEnd()
    {
        string cookie = await this.LoginAsync();
        Session player = await this.ConnectAsync("player-timed", cookie, null);
        PlayerHandle handle = this.Active("player-timed")!.Handle;
        WireU64 epoch = handle.NextEpoch();
        await PrepareAsync(player, handle, epoch);
        PlayerEvents events = handle.Subscribe();
        WireU64 applied = handle.Skip(epoch, 100);
        await player.Control.SendAsync(ResultOf(player, epoch, applied, ControlPhase.Applied));
        Assert.Equal((applied, ControlPhase.Applied), await NextResultAsync(events));
        WireU64 paused = handle.PauseFor(epoch, 100);
        WireU64 resumed = handle.ResumeAt(epoch, 1000);

        await player.DisposeAsync();
        (WireU64 Command, ControlPhase Phase)[] ended = [await NextResultAsync(events), await NextResultAsync(events)];
        Assert.Equal(
            [(paused, ControlPhase.Completed), (resumed, ControlPhase.Applied)],
            ended.OrderBy(result => result.Command.Value));

        SessionResume resume = AtTheStart(player, epoch);
        await using Session back = await this.ConnectAsync("player-timed", cookie, resume);
        Assert.True(back.Welcome.Resumed);
        // The player may still answer a command it received: the session stays
        await back.Control.SendAsync(ResultOf(back, epoch, paused, ControlPhase.Applied));
        WireU64 next = handle.PauseFor(epoch, 100);
        await back.Control.SendAsync(ResultOf(back, epoch, next, ControlPhase.Applied));
        Assert.Equal((next, ControlPhase.Applied), await NextResultAsync(events));
        Assert.False(handle.IsDisconnected);
    }

    /// <summary>
    /// The results a player gives of its timed commands reach the subscribers: one replaced before its turn ends
    /// superseded without having been applied. A completion of a command never applied ends the session
    /// </summary>
    [Fact]
    public async Task ACommandReplacedBeforeItsTurnEndsSuperseded()
    {
        string cookie = await this.LoginAsync();
        await using Session player = await this.ConnectAsync("player-results", cookie, null);
        PlayerHandle handle = this.Active("player-results")!.Handle;
        WireU64 epoch = handle.NextEpoch();
        await PrepareAsync(player, handle, epoch);
        PlayerEvents events = handle.Subscribe();
        foreach (ControlPhase[] phases in new ControlPhase[][]
                 {
                     [ControlPhase.Superseded],
                     [ControlPhase.Applied, ControlPhase.Superseded],
                     [ControlPhase.Applied, ControlPhase.Completed],
                 })
        {
            WireU64 command = handle.PauseFor(epoch, 100);
            foreach (ControlPhase phase in phases)
            {
                await player.Control.SendAsync(ResultOf(player, epoch, command, phase));
                Assert.Equal((command, phase), await NextResultAsync(events));
            }
        }
        Assert.False(handle.IsDisconnected);

        await player.Control.SendAsync(ResultOf(player, epoch, handle.PauseFor(epoch, 100), ControlPhase.Completed));
        await WaitForAsync(() => Task.FromResult(handle.IsDisconnected));
    }

    /// <summary>
    /// The volume of a player is 0 on every new output, and the music server is told; the level set since then stays
    /// when the player reconnects on the same output
    /// </summary>
    [Fact]
    public async Task ANewOutputStartsAtVolumeZero()
    {
        string cookie = await this.LoginAsync();
        MusicServer server = new MusicServer();
        Task running = this.PlayFrom(server).RunAsync(this._shutdown.Token);

        await (await this.ConnectAsync("player-output", cookie, null)).DisposeAsync();
        await WaitForAsync(() => Task.FromResult(server.Told.Count == 1));
        server.Set(70);
        await using Session player = await this.ConnectAsync("player-output", cookie, null);
        await WaitForAsync(() => Task.FromResult(server.Sessions == 2));
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        Assert.Equal([0], server.Told);

        PlayerInfo info = Hello("player-output").Info;
        await player.Control.SendAsync(new ControlMessage.PlayerInfoChanged
        {
            Session = player.Welcome.Session,
            Info = info with { Device = info.Device! with { Id = "another" } },
        });
        await WaitForAsync(() => Task.FromResult(server.Told.Count == 2));
        Assert.Equal([0, 0], server.Told);

        await this._shutdown.CancelAsync();
        await running;
    }

    /// <summary>
    /// The volume of a player is fixed while the output it declares has a fixed volume of its own
    /// </summary>
    [Fact]
    public async Task TheVolumeIsFixedAsThePlayerDeclaresIt()
    {
        await using Session player = await this.ConnectAsync("player-fixed", await this.LoginAsync(), null);
        PlayerInfo software = Hello("player-fixed").Info;
        PlayerInfo full = software with { Options = software.Options! with { Volume = VolumeControl.Fixed } };
        PlayerInfo application = full with { Device = full.Device! with { Backend = OutputBackend.External("Phone") } };
        Assert.False(this._registry.HasFixedVolume("player-fixed"));

        foreach (PlayerInfo info in new PlayerInfo[] { full, application, full, software })
        {
            bool expected = info == full;
            await player.Control.SendAsync(
                new ControlMessage.PlayerInfoChanged { Session = player.Welcome.Session, Info = info });
            await WaitForAsync(() => Task.FromResult(this._registry.HasFixedVolume("player-fixed") == expected));
        }
    }

    /// <summary>
    /// A level of the player goes to the session that holds its volume, also while the music server has no zone of the
    /// player to take it: the music server then holds the level
    /// </summary>
    [Fact]
    public async Task ALevelOfThePlayerGoesToTheSessionThatHoldsItsVolume()
    {
        MusicServer server = new MusicServer { Zone = new AbsentZone() };
        Task running = this.PlayFrom(server).RunAsync(this._shutdown.Token);
        ControlMessage.Hello hello = Hello("player-level");
        DeviceInfo application = hello.Info.Device! with { Backend = OutputBackend.External("USB") };
        hello = hello with { Info = hello.Info with { Device = application } };
        await using Session player = await this.OpenAsync(hello, await this.LoginAsync());
        await player.Control.SendAsync(Level(player, 20));

        await WaitForAsync(() => Task.FromResult(server.Told.Count == 1));
        Assert.Equal([20], server.Told);
        PlayerHandle handle = this.Active("player-level")!.Handle;
        await WaitForAsync(() =>
        {
            handle.Feed(new Notify(), out PendingVolume? held);
            return Task.FromResult(held is null);
        });

        await this._shutdown.CancelAsync();
        await running;
    }

    /// <summary>
    /// A session that opens while a level of the player is being stored gets the level once: as a message once it is
    /// stored, while one that opens later finds it already there
    /// </summary>
    [Fact]
    public async Task ALevelBeingStoredReachesASessionOnce()
    {
        await using Session player = await this.ConnectAsync("player-once", await this.LoginAsync(), null);
        ActivePlayer active = this.Active("player-once")!;
        active.Handle.MusicServerVolume(true, new MusicServer().VolumeCurve);

        await active.Handle.VolumeWrites.WaitAsync();
        Task<InboundDisposition> stored =
            this._registry.HandleInboundAsync(active.Id, active.Generation, Level(player, 20)).AsTask();
        PlayerFeed opened = active.Handle.Feed(new Notify(), out PendingVolume? found);
        active.Handle.VolumeWrites.Release();
        await stored;

        Assert.Null(found);
        Assert.Equal(20, Assert.IsType<ControlMessage.DeviceVolumeChanged>(opened.TryRecv()).NeutralVolume);
        PlayerFeed later = active.Handle.Feed(new Notify(), out found);
        Assert.Equal(20, found?.NeutralVolume);
        Assert.Null(later.TryRecv());
    }

    /// <summary>
    /// A level the player sent before it prepared an epoch is the volume of that epoch, and one it sent after follows,
    /// also when the session finds all of them at once
    /// </summary>
    [Fact]
    public async Task ALevelSentBeforePreparedIsTheVolumeOfTheEpoch()
    {
        await using Session player = await this.ConnectAsync("player-order", await this.LoginAsync(), null);
        ActivePlayer active = this.Active("player-order")!;
        WireU64 epoch = active.Handle.NextEpoch();
        (_, ControlMessage.Prepared prepared) = await OpenEpochAsync(player, active.Handle, epoch);
        // The output holds a level already
        OutputLevel output = new OutputLevel();
        output.Follow(this._registry.OutputOf(active.Id, active.Generation)!);
        output.Held = true;
        output.Applied = true;
        MusicServer server = new MusicServer();
        active.Handle.MusicServerVolume(true, server.VolumeCurve);
        Assert.IsType<ControlMessage.MusicServerVolume>(await player.Control.ReadAsync());
        PlayerActor actor = new PlayerActor(
            active, this._registry, null!, null!, null!, null!, null!, server, server.VolumeCurve, output,
            NullLogger.Instance);
        Connection connection = new Connection(
            actor, await server.ConnectAsync(CancellationToken.None),
            new MusicServerVolume(server.VolumeCurve, server, null), this._shutdown.Token);
        CurrentOf(connection) = new CurrentTrack
        {
            Epoch = epoch, StreamId = epoch, Setup = this._registry.TrackSetup(active.Id, active.Generation)!,
            Release = Channel.CreateUnbounded<uint>().Writer, Cancel = new CancellationTokenSource(),
            Task = Task.CompletedTask, Autoplay = false, StartsPrepared = false, Running = false,
            Requests = new Dictionary<ulong, TrackRequest>(),
        };
        // The session takes the volume of the music server first, and finds all the rest when it looks for more
        server.Asked = () =>
        {
            foreach (ControlMessage message in new ControlMessage[] { Level(player, 10), prepared, Level(player, 20) })
                this._registry.HandleInboundAsync(active.Id, active.Generation, message)
                    .AsTask().GetAwaiter().GetResult();
            Assert.True(TracksOf(connection).Writer.TryWrite(new TrackEvent.Prepared(
                epoch, epoch, prepared.Format, null,
                new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))));
        };
        Task running = Task.Run(connection.RunAsync);

        foreach (int level in new int[] { 10, 20 })
        {
            ControlMessage.Volume volume = Assert.IsType<ControlMessage.Volume>(await player.Control.ReadAsync());
            Assert.Equal((epoch, level, true), (volume.Epoch, volume.NeutralVolume, volume.Reported));
        }

        await this._shutdown.CancelAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => running);
    }

    /// <summary>
    /// A music server that cannot be told a volume is set to another level only when one stands that is not the one it
    /// held: a fade that comes back to it is none
    /// </summary>
    [Fact]
    public async Task AFadeIsNotAnotherLevel()
    {
        TimeSpan standing = TimeSpan.FromMilliseconds(1100);
        SettledLevels levels = new SettledLevels();
        SessionCommand.Volume held = MusicServer.Level(70);

        levels.Received(held);
        await Task.Delay(standing);
        Assert.Null(levels.Chosen());
        foreach (int volume in new int[] { 40, 0, 40, 70 })
            levels.Received(MusicServer.Level(volume));
        await Task.Delay(standing);
        Assert.Null(levels.Chosen());
        levels.Received(MusicServer.Level(40));
        Assert.Null(levels.Chosen());
        await Task.Delay(standing);
        Assert.Equal(MusicServer.Level(40), levels.Chosen());
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The output configuration of a player that writes to stdout with a software volume
    /// </summary>
    private static readonly OutputConfig StdoutOutput = new OutputConfig
    {
        Device = new DeviceRef { Backend = OutputBackend.Stdout },
        Volume = VolumeControl.Software,
        Access = DeviceAccess.Shared,
        RatesHz = ValueList.Create<uint>([48_000]),
        AlsaDoubleOpen = false,
        AlsaPcmBridge = false,
        RateChangeDelayMs = 0,
        DsdSwitchDelayMs = 0,
    };

    /// <summary>
    /// The window the test players grant: 64 KiB
    /// </summary>
    private const ulong Window = 64 * 1024;

    /// <summary>
    /// The frames of a test block: 1 KiB of stereo 32-bit PCM
    /// </summary>
    private const ulong BlockUnits = 128;

    /// <summary>
    /// Logs a new device in through the proxy, with the code of the next unused step: a step logs in once
    /// </summary>
    /// <returns>The <c>Cookie</c> header of its session</returns>
    private async Task<string> LoginAsync()
    {
        string code = new Totp(this._secret).ComputeTotp(DateTime.UtcNow.AddSeconds(30 * this._logins++));
        RemoteLogin login = await this._auth.LoginRemoteAsync(IPAddress.Loopback, new LuxHPA.Api.LoginRequest(Password, code), "Phone");
        return AuthService.SessionCookieValue(login.Session.Token);
    }

    /// <summary>
    /// Connects player <paramref name="id"/> up to its ready session
    /// </summary>
    /// <param name="id">The player id</param>
    /// <param name="cookie">The <c>Cookie</c> header of the device</param>
    /// <param name="resume">The session the player resumes, if any</param>
    /// <returns>The connections and the <c>Welcome</c></returns>
    private async Task<Session> ConnectAsync(string id, string cookie, SessionResume? resume)
    {
        Session session = await this.OpenAsync(Hello(id) with { Resume = resume }, cookie);
        Assert.IsType<ControlMessage.SetLogLevel>(await session.Control.ReadAsync());
        return session;
    }

    /// <summary>
    /// Connects a player with <paramref name="hello"/> and attaches its audio, up to <c>SessionReady</c>
    /// </summary>
    /// <param name="hello">The <c>Hello</c> of the player</param>
    /// <param name="cookie">The session cookie</param>
    /// <returns>The connections of the player</returns>
    private async Task<Session> OpenAsync(ControlMessage.Hello hello, string cookie)
    {
        PlayerConnection control = await PlayerConnection.OpenAsync(this._proxied, PlayerPaths.Control, true, cookie);
        await control.SendAsync(hello);
        ControlMessage.Welcome welcome = Assert.IsType<ControlMessage.Welcome>(await control.ReadAsync());
        PlayerConnection audio = await PlayerConnection.OpenAsync(this._proxied, PlayerPaths.Audio, false, cookie);
        await audio.SendAsync(new ControlMessage.AttachAudio { Session = welcome.Session, AudioToken = welcome.AudioToken });
        Assert.IsType<ControlMessage.AudioAttached>((await audio.ReadFrameAsync())?.Control);
        Assert.IsType<ControlMessage.SessionReady>(await control.ReadAsync());
        return new Session(control, audio, welcome);
    }

    /// <summary>
    /// Registers player <paramref name="id"/> and saves <see cref="StdoutOutput"/> as its configuration
    /// </summary>
    /// <param name="id">The player id</param>
    /// <param name="cookie">The session cookie</param>
    private async Task SaveStdoutAsync(string id, string cookie)
    {
        await using Session player = await this.OpenAsync(ServerHello(id), cookie);
        Assert.True(await new PlayerStore(this._database).SaveOutputConfigAsync(
            id, "Desk", new SavedOutput(StdoutOutput, null), CancellationToken.None));
    }

    /// <summary>
    /// Connects player <paramref name="id"/>, which gets its saved configuration, and drops its connections before it
    /// declares an output
    /// </summary>
    /// <param name="id">The player id</param>
    /// <param name="cookie">The session cookie</param>
    /// <param name="answered">Whether the player answers that it applied the configuration</param>
    /// <returns>What the player resumes with</returns>
    private async Task<SessionResume> LoseWhileApplyingAsync(string id, string cookie, bool answered)
    {
        await this.SaveStdoutAsync(id, cookie);
        await using Session player = await this.OpenAsync(ServerHello(id), cookie);
        ControlMessage.SetOutputConfig saved =
            Assert.IsType<ControlMessage.SetOutputConfig>(await player.Control.ReadAsync());
        if (answered)
        {
            await player.Control.SendAsync(Applied(saved, ConfigResult.Applied));
            await Task.Delay(TimeSpan.FromMilliseconds(200));
        }
        return NoEpoch(player);
    }

    /// <summary>
    /// What <paramref name="player"/> resumes with when it has no epoch open
    /// </summary>
    /// <param name="player">The player</param>
    /// <returns>The resume</returns>
    private static SessionResume NoEpoch(Session player) =>
        new SessionResume { Token = player.Welcome.ResumeToken, Epoch = null, NextSequence = 0, TotalGrantedBytes = 0 };

    /// <summary>
    /// What <paramref name="player"/> resumes with when it has <paramref name="epoch"/> open with its window granted,
    /// and no block of it
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="epoch">The epoch</param>
    /// <returns>The resume</returns>
    private static SessionResume AtTheStart(Session player, WireU64 epoch) =>
        NoEpoch(player) with { Epoch = epoch, TotalGrantedBytes = Window };

    /// <summary>
    /// The state of player <paramref name="id"/>
    /// </summary>
    /// <param name="id">The player id</param>
    /// <returns>The state</returns>
    private async Task<PlayerState> StateAsync(string id) =>
        (await this._registry.OutputContextAsync(id, CancellationToken.None))!.State;

    /// <summary>
    /// Declares the formats and the information of a player that applied its configuration
    /// </summary>
    /// <param name="player">The player</param>
    private static async Task DeclareAsync(Session player)
    {
        ControlMessage.Hello declared = Hello("declared");
        await player.Control.SendAsync(new ControlMessage.CapabilitiesChanged
        {
            Session = player.Welcome.Session, Capabilities = declared.Capabilities!,
        });
        await player.Control.SendAsync(
            new ControlMessage.PlayerInfoChanged { Session = player.Welcome.Session, Info = declared.Info });
    }

    /// <summary>
    /// Answers the request of the devices of <paramref name="player"/>
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="listed">Its devices</param>
    private static async Task AnswerDevicesAsync(Session player, params ListedDevice[] listed)
    {
        ControlMessage.ListDevices list = Assert.IsType<ControlMessage.ListDevices>(await player.Control.ReadAsync());
        await player.Control.SendAsync(new ControlMessage.Devices
        {
            Session = list.Session,
            RequestId = list.RequestId,
            Backends = [OutputBackend.CoreAudio, OutputBackend.Wasapi],
            Listed = [.. listed],
        });
    }

    /// <summary>
    /// Answers the request to read <paramref name="device"/>, which the player cannot open
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="device">The device</param>
    private static async Task AnswerUnreadAsync(Session player, DeviceRef device)
    {
        ControlMessage.QueryDevice query = Assert.IsType<ControlMessage.QueryDevice>(await player.Control.ReadAsync());
        await player.Control.SendAsync(new ControlMessage.DeviceQueried
        {
            Session = query.Session,
            RequestId = query.RequestId,
            Device = device,
            HardwareVolume = false,
            Error = "unread",
        });
    }

    /// <summary>
    /// The result a player gives of a timed command
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="epoch">The epoch of the command</param>
    /// <param name="command">The command</param>
    /// <param name="phase">What the player did with it</param>
    /// <returns>The result</returns>
    private static ControlMessage.ControlResult ResultOf(
        Session player, WireU64 epoch, WireU64 command, ControlPhase phase) =>
        new ControlMessage.ControlResult
        {
            Session = player.Welcome.Session,
            Epoch = epoch,
            CommandId = command,
            Phase = phase,
            Position = default,
            PositionQuality = PositionQuality.Unavailable,
        };

    /// <summary>
    /// The next result of a timed command the subscribers get, within 5 s
    /// </summary>
    /// <param name="events">The subscription</param>
    /// <returns>The command and what happened to it</returns>
    private static async Task<(WireU64 Command, ControlPhase Phase)> NextResultAsync(PlayerEvents events)
    {
        using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            if (await events.RecvAsync(timeout.Token) is ControlMessage.ControlResult result)
                return (result.CommandId, result.Phase);
        }
    }

    /// <summary>
    /// Waits for <paramref name="condition"/>, for at most 5 s
    /// </summary>
    /// <param name="condition">What the registry reaches once it handled the messages of the player</param>
    private static async Task WaitForAsync(Func<Task<bool>> condition)
    {
        using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!await condition())
            await Task.Delay(10, timeout.Token);
    }

    /// <summary>
    /// The playback of the players from <paramref name="server"/>, without the engine that plays a track
    /// </summary>
    /// <param name="server">The music server</param>
    /// <returns>The playback</returns>
    private PlaybackService PlayFrom(MusicServer server) => new PlaybackService(
        this._registry, null!, null!, null!, null!, null!, () => server,
        new Watch<PlaybackSettings>(new PlaybackSettings(1, 1, null!)), NullLogger.Instance);

    /// <summary>
    /// The message of a level set on the device of a player, whose control has the steps of the neutral volume
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="volume">The neutral volume of the level</param>
    /// <returns>The message</returns>
    private static ControlMessage.DeviceVolumeChanged Level(Session player, int volume) =>
        new ControlMessage.DeviceVolumeChanged
        {
            Session = player.Welcome.Session,
            NeutralVolume = volume,
            Device = new DeviceVolume.Steps { Left = volume, Right = volume, Minimum = 0, Maximum = 100, Muted = false },
        };

    /// <summary>
    /// The events of the track tasks of <paramref name="connection"/>
    /// </summary>
    /// <param name="connection">The session</param>
    /// <returns>The field</returns>
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_tracks")]
    private static extern ref Channel<TrackEvent> TracksOf(Connection connection);

    /// <summary>
    /// The track that owns the player in <paramref name="connection"/>
    /// </summary>
    /// <param name="connection">The session</param>
    /// <returns>The field</returns>
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_current")]
    private static extern ref CurrentTrack? CurrentOf(Connection connection);

    /// <summary>
    /// The player <paramref name="id"/> as the playback sees it
    /// </summary>
    /// <param name="id">The player id</param>
    /// <returns>The player, <see langword="null"/> when it has no session</returns>
    private ActivePlayer? Active(string id) => this._registry.Lifecycle.Current.Value.Players.SingleOrDefault(player => player.Id == id);

    /// <summary>
    /// Opens <paramref name="epoch"/> in stereo 32-bit PCM at 48 kHz, and answers it with <c>Prepared</c> and the
    /// window
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="handle">Its handle</param>
    /// <param name="epoch">The epoch</param>
    /// <param name="credited">Whether the player grants its window</param>
    /// <returns>The <c>Prepared</c> of the player</returns>
    private static async Task<ControlMessage.Prepared> PrepareAsync(
        Session player, PlayerHandle handle, WireU64 epoch, bool credited = true)
    {
        (PlayerEvents events, ControlMessage.Prepared prepared) = await OpenEpochAsync(player, handle, epoch);
        await player.Control.SendAsync(prepared);
        await handle.WaitPreparedAsync(events, epoch, prepared.Format, CancellationToken.None);
        if (!credited)
            return prepared;
        await player.Control.SendAsync(new ControlMessage.Credit { Session = prepared.Session, Epoch = epoch, TotalGrantedBytes = new WireU64(Window) });
        while (!handle.HasCredit(epoch, new WireU64(Window)))
            await Task.Delay(10);
        return prepared;
    }

    /// <summary>
    /// Opens <paramref name="epoch"/> in stereo 32-bit PCM at 48 kHz, up to the <c>Prepare</c> the player receives
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="handle">Its handle</param>
    /// <param name="epoch">The epoch</param>
    /// <returns>The messages of the player from then on, and the <c>Prepared</c> it is to answer with</returns>
    private static async Task<(PlayerEvents Events, ControlMessage.Prepared Answer)> OpenEpochAsync(
        Session player, PlayerHandle handle, WireU64 epoch)
    {
        AudioFormat format = Hello("format").Capabilities!.Formats[0];
        PlayerEvents events = handle.Prepare(epoch, format, new WireU64(0), new WireU64(0), new WireU64(0));
        ControlMessage.Prepare prepare = Assert.IsType<ControlMessage.Prepare>(await player.Control.ReadAsync());
        return (events, new ControlMessage.Prepared
        {
            Session = prepare.Session,
            Epoch = epoch,
            Format = format,
            LatencyUnits = prepare.LatencyUnits,
            Output = new OutputDevice
            {
                Format = new DeviceFormat.Pcm { SampleRateHz = 48_000, Sample = DeviceSample.S32Le },
                Volume = VolumeControl.Software,
            },
        });
    }

    /// <summary>
    /// Sends block <paramref name="sequence"/> of <paramref name="epoch"/>: 1 KiB whose bytes are the sequence
    /// </summary>
    /// <param name="handle">The handle of the player</param>
    /// <param name="epoch">The epoch</param>
    /// <param name="sequence">The block</param>
    private static async Task SendBlockAsync(PlayerHandle handle, WireU64 epoch, ulong sequence)
    {
        byte[] data = ArrayPool<byte>.Shared.Rent(1024);
        data.AsSpan(0, 1024).Fill((byte)sequence);
        await handle.SendAudioAsync(
            new AudioBlock(epoch, new WireU64(sequence), new WireU64(sequence * BlockUnits), (uint)BlockUnits, data, 1024),
            new Notify(),
            CancellationToken.None);
    }

    /// <summary>
    /// The answer of a player to <paramref name="config"/>
    /// </summary>
    /// <param name="config">The configuration sent to the player</param>
    /// <param name="result">What the player did with it</param>
    /// <returns>The answer</returns>
    private static ControlMessage.OutputConfigApplied Applied(ControlMessage.SetOutputConfig config, ConfigResult result) =>
        new ControlMessage.OutputConfigApplied { Session = config.Session, RequestId = config.RequestId, Result = result };

    /// <summary>
    /// The <c>Hello</c> of the player <paramref name="id"/> that LuxDSP configures: without name, options, device and
    /// formats
    /// </summary>
    /// <param name="id">The player id</param>
    /// <returns>The <c>Hello</c></returns>
    private static ControlMessage.Hello ServerHello(string id) => Hello(id) with
    {
        ConfigSource = ConfigSource.Server,
        Name = null,
        Info = Hello(id).Info with { Options = null, Device = null },
        Capabilities = null,
    };

    /// <summary>
    /// The <c>Hello</c> of the player <paramref name="id"/> that LuxDSP configures and that plays with a configuration:
    /// it declares its output when it resumes
    /// </summary>
    /// <param name="id">The player id</param>
    /// <param name="resume">The session it resumes</param>
    /// <returns>The <c>Hello</c></returns>
    private static ControlMessage.Hello DeclaringHello(string id, SessionResume resume) =>
        Hello(id) with { ConfigSource = ConfigSource.Server, Name = null, Resume = resume };

    /// <summary>
    /// The <c>Hello</c> of player <paramref name="id"/>, which writes stereo 32-bit PCM at 48 kHz to stdout
    /// </summary>
    /// <param name="id">The player id</param>
    /// <returns>The message</returns>
    private static ControlMessage.Hello Hello(string id) => new ControlMessage.Hello
    {
        PlayerId = id,
        ConfigSource = ConfigSource.Player,
        Name = id,
        Info = new PlayerInfo
        {
            Version = new PlayerVersion { Version = "1.0.0" },
            Platform = new PlayerPlatform { Os = "linux", Arch = "x86_64" },
            Options = new StartOptions
            {
                Access = DeviceAccess.Shared,
                Volume = VolumeControl.Software,
                FollowsMusicServer = true,
                OutputBufferBytes = 1 << 20,
                RateChangeDelayMs = 0,
                DsdSwitchDelayMs = 0,
            },
            Device = new DeviceInfo { Backend = OutputBackend.Stdout, Id = "-" },
        },
        Capabilities = new Capabilities
        {
            Formats = ValueList.Create<AudioFormat>(
            [
                new AudioFormat.Pcm
                {
                    SampleType = PcmSampleType.SignedInteger,
                    ValidBits = 32,
                    SlotBits = 32,
                    Endianness = Endianness.Little,
                    SampleRateHz = 48_000,
                    Channels = 2,
                },
            ]),
            MaxAudioPayload = 16 * 1024,
        },
        PlayerJiffies = 0,
        ProtocolVersion = ProtocolVersion.Current,
    };

    #endregion

    #region Nested classes

    /// <summary>
    /// The two connections of a player and the <c>Welcome</c> of its session
    /// </summary>
    /// <param name="Control">The control connection</param>
    /// <param name="Audio">The audio connection</param>
    /// <param name="Welcome">The <c>Welcome</c></param>
    private sealed record Session(PlayerConnection Control, PlayerConnection Audio, ControlMessage.Welcome Welcome) : IAsyncDisposable
    {
        /// <summary>
        /// Closes both connections
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            await this.Control.DisposeAsync();
            await this.Audio.DisposeAsync();
        }
    }

    /// <summary>
    /// The client side of a connection of a player: control messages written as binary WebSocket messages, and the
    /// frames of the server read as one stream
    /// </summary>
    private sealed class PlayerConnection : IAsyncDisposable
    {
        #region Fields

        /// <summary>
        /// The stream over the WebSocket
        /// </summary>
        private readonly WebSocketStream _stream;

        /// <summary>
        /// The frames from the server
        /// </summary>
        private readonly FrameReader _reader;

        /// <summary>
        /// The encoder of the frames towards the server
        /// </summary>
        private readonly FrameWriter _frames = new FrameWriter();

        #endregion

        #region Constructor

        /// <summary>
        /// The connection on <paramref name="socket"/>
        /// </summary>
        /// <param name="socket">The open WebSocket</param>
        /// <param name="control">The connection is a control one, whose first frame may announce another version</param>
        private PlayerConnection(ClientWebSocket socket, bool control)
        {
            this._stream = WebSocketStream.Create(socket, WebSocketMessageType.Binary, ownsWebSocket: true);
            this._reader = new FrameReader(PipeReader.Create(this._stream, new StreamPipeReaderOptions(leaveOpen: true)), control);
        }

        #endregion

        #region Public methods

        /// <summary>
        /// Opens the connection at <paramref name="path"/> of <paramref name="server"/>
        /// </summary>
        /// <param name="server">The address of the server</param>
        /// <param name="path">The route of the connection</param>
        /// <param name="control">The connection is a control one</param>
        /// <param name="cookie">The <c>Cookie</c> header of the upgrade; <see langword="null"/> for none</param>
        /// <returns>The open connection</returns>
        public static async Task<PlayerConnection> OpenAsync(Uri server, string path, bool control, string? cookie = null)
        {
            ClientWebSocket socket = new ClientWebSocket();
            if (cookie is not null)
                socket.Options.SetRequestHeader("Cookie", cookie);
            await socket.ConnectAsync(new Uri(server, path), CancellationToken.None);
            return new PlayerConnection(socket, control);
        }

        /// <summary>
        /// Closes the connection as a player that gives its session up
        /// </summary>
        public Task LeaveAsync() =>
            PlayerClose.SendAsync(this._stream.WebSocket, PlayerClose.Leaving, CancellationToken.None);

        /// <summary>
        /// Sends <paramref name="message"/> in one WebSocket message
        /// </summary>
        /// <param name="message">The control message</param>
        public async Task SendAsync(ControlMessage message)
        {
            ArrayBufferWriter<byte> frame = new ArrayBufferWriter<byte>();
            this._frames.WriteControl(message, frame);
            await this._stream.WriteAsync(frame.WrittenMemory);
        }

        /// <summary>
        /// The next control message from the server other than a heartbeat, each within 5 s; <see langword="null"/>
        /// when the server closed
        /// </summary>
        /// <returns>The message, <see langword="null"/> when the server closed</returns>
        public async Task<ControlMessage?> ReadAsync() => (await this.ReadFrameAsync())?.Control;

        /// <summary>
        /// The next frame from the server other than a heartbeat, each within 5 s; <see langword="null"/> when the
        /// server closed. The audio data of a frame holds until the next read
        /// </summary>
        /// <returns>The frame, <see langword="null"/> when the server closed</returns>
        public async Task<DecodedFrame?> ReadFrameAsync()
        {
            while (true)
            {
                DecodedFrame? frame = await this._reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                if (frame?.Control is not ControlMessage.Heartbeat)
                    return frame;
            }
        }

        /// <summary>
        /// Closes the connection
        /// </summary>
        public async ValueTask DisposeAsync() => await this._stream.DisposeAsync();

        #endregion
    }

    /// <summary>
    /// A music server that sends its volume at each session, and takes those it is told
    /// </summary>
    private sealed class MusicServer : ISource, ISourcePlayer, ICommandSource, IReportSink, IVolumeReturn
    {
        #region Static fields

        /// <summary>
        /// The curve of the volumes
        /// </summary>
        private static readonly VolumeCurve s_curve = VolumeCurve.FromLevels(volume => volume == 0 ? null : (volume - 100) / 2.0);

        #endregion

        #region Fields

        /// <summary>
        /// The volumes the session has not taken yet
        /// </summary>
        private Channel<SessionCommand> _commands = Channel.CreateUnbounded<SessionCommand>();

        /// <summary>
        /// The volume
        /// </summary>
        private int _volume = 70;

        #endregion

        #region Public methods

        /// <summary>
        /// The command of a volume, 0.5 dB a step with silence at 0
        /// </summary>
        /// <param name="volume">The volume</param>
        /// <returns>The command</returns>
        public static SessionCommand.Volume Level(int volume)
        {
            uint gain = (uint)s_curve.GainForVolume(volume);
            return new SessionCommand.Volume(gain, gain, volume, false);
        }

        /// <summary>
        /// Sets the volume and sends it to the session
        /// </summary>
        /// <param name="volume">The volume</param>
        public void Set(int volume)
        {
            this._volume = volume;
            this._commands.Writer.TryWrite(Level(volume));
        }

        /// <inheritdoc/>
        public int? Send(int volume)
        {
            this.Told.Add(volume);
            this.Set(volume);
            return volume;
        }

        /// <inheritdoc/>
        public ISourcePlayer Attach(PlayerIdentity player) => this;

        /// <inheritdoc/>
        public Task<LuxDsp.Sources.Session> ConnectAsync(CancellationToken cancellation)
        {
            this._commands = Channel.CreateUnbounded<SessionCommand>();
            this.Set(this._volume);
            this.Sessions++;
            return Task.FromResult(new LuxDsp.Sources.Session(this, this, this.Zone is null ? null : this));
        }

        /// <inheritdoc/>
        public async ValueTask<SessionCommand?> NextAsync(CancellationToken cancellation)
        {
            if (this.Asked is Action asked)
            {
                this.Asked = null;
                asked();
            }
            return await this._commands.Reader.ReadAsync(cancellation);
        }

        /// <inheritdoc/>
        public ValueTask ReserveAsync(CancellationToken cancellation) => ValueTask.CompletedTask;

        /// <inheritdoc/>
        public void Send(SessionEvent sessionEvent, in PlaybackReport report)
        {
        }

        /// <inheritdoc/>
        public void SourceResponse(ReadOnlySpan<byte> head)
        {
        }

        /// <inheritdoc/>
        public void Metadata(ReadOnlySpan<byte> bytes)
        {
        }

        /// <inheritdoc/>
        public void RefuseTrack()
        {
        }

        /// <inheritdoc/>
        public void Ir(uint code, uint playerJiffies)
        {
        }

        /// <inheritdoc/>
        public Task CloseAsync() => Task.CompletedTask;

        /// <inheritdoc/>
        public void Dispose()
        {
        }

        /// <inheritdoc/>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        #endregion

        #region Properties

        /// <summary>
        /// The volumes the music server was told, in order
        /// </summary>
        public List<int> Told { get; } = new List<int>();

        /// <summary>
        /// Runs once, when the session asks for its first command; <see langword="null"/> for nothing
        /// </summary>
        public Action? Asked { get; set; }

        /// <summary>
        /// The sessions opened
        /// </summary>
        public int Sessions { get; private set; }

        /// <inheritdoc/>
        public string Kind => "test";

        /// <inheritdoc/>
        public VolumeCurve VolumeCurve => s_curve;

        /// <summary>
        /// The zone of the player in a music server whose sessions hold the volume; <see langword="null"/> when the
        /// music server holds it
        /// </summary>
        public IVolumeReturn? Zone { get; init; }

        /// <inheritdoc/>
        public IVolumeReturn? VolumeReturn => this.Zone ?? this;

        /// <inheritdoc/>
        public Watch<string?> Failure { get; } = new Watch<string?>(null);

        #endregion
    }

    /// <summary>
    /// The zone of a player before the music server has one: it takes no volume
    /// </summary>
    private sealed class AbsentZone : IVolumeReturn
    {
        /// <inheritdoc/>
        public int? Send(int volume) => null;

        /// <inheritdoc/>
        public Watch<string?> Failure { get; } = new Watch<string?>("roon_volume_not_sent");
    }

    #endregion
}
