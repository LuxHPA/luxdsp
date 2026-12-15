using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Engine;
using LuxDsp.Engine.Players;
using LuxDsp.Server.Api;
using LuxDsp.Server.Configuration;
using LuxDsp.Server.Data;
using LuxDsp.Server.Security;
using LuxHPA.Common.Database;
using LuxHPA.Protocol;
using OtpNet;
using LogLevel = LuxHPA.Protocol.Messages.LogLevel;
using System.Security.Cryptography;
using LuxHPA.Protocol.Framing;
using LuxHPA.Protocol.Messages;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The WebSocket routes of the players through the trusted proxy, <c>::1</c> on a free loopback port: the upgrade needs
/// a session, and the revocation of its device ends the connection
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
    /// The registry of the players
    /// </summary>
    private PlayerRegistry _registry = null!;

    /// <summary>
    /// The data directory of the test, deleted at the end
    /// </summary>
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"luxdsp-connections-{Guid.NewGuid():N}");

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

    #endregion

    #region Public methods

    /// <summary>
    /// Starts a server with the origin of the requests, the sessions and the routes of the players, a heartbeat of
    /// 250 ms and a timeout of 1 s
    /// </summary>
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(this._directory);
        SqliteDatabase database = new SqliteDatabase(Path.Combine(this._directory, "luxdsp.sqlite3"));
        await new EngineSchema().ApplyAsync(database);
        await new ServerSchema().ApplyAsync(database);
        this._registry = new PlayerRegistry(database, () => null, NullLogger.Instance, _ => { });
        PlayerTransport transport = new PlayerTransport(this._registry, TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1), NullLogger.Instance);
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
    /// Stops the transport and the server and deletes the data directory
    /// </summary>
    public async Task DisposeAsync()
    {
        await this._shutdown.CancelAsync();
        await this._transport;
        await this._app.DisposeAsync();
        this._shutdown.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(this._directory, true);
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

    #endregion

    #region Private methods

    /// <summary>
    /// The <c>Hello</c> of player <paramref name="id"/>, which writes stereo 32-bit PCM at 48 kHz to stdout
    /// </summary>
    /// <param name="id">The player id</param>
    /// <returns>The message</returns>
    private static ControlMessage.Hello Hello(string id) => new ControlMessage.Hello
    {
        PlayerId = id,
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
        public async Task<ControlMessage?> ReadAsync()
        {
            while (true)
            {
                DecodedFrame? frame = await this._reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                if (frame?.Control is not ControlMessage.Heartbeat)
                    return frame?.Control;
            }
        }

        /// <summary>
        /// Closes the connection
        /// </summary>
        public async ValueTask DisposeAsync() => await this._stream.DisposeAsync();

        #endregion
    }

    #endregion
}
