// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

// LuxDSP server
//
// LuxDSP sits between the music server and LuxPlayer. An HTTP API, a live hub and the web UI configure
// the runtime settings and show the state of the server and of its SoX engine

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Data.Sqlite;
using LuxDsp.Engine;
using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Playback;
using LuxDsp.Engine.Players;
using LuxDsp.Engine.Profiles;
using LuxDsp.Server.Admin;
using LuxDsp.Server.Api;
using LuxDsp.Server.Components;
using LuxDsp.Server.Configuration;
using LuxDsp.Server.Data;
using LuxDsp.Server.Discovery;
using LuxDsp.Server.Live;
using LuxDsp.Server.Logging;
using LuxDsp.Server.Security;
using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources;
using LuxDsp.Sources.Jellyfin;
using LuxDsp.Sources.Lms;
using LuxDsp.Sources.OpenSubsonic;
using LuxDsp.Sources.Plex;
using LuxDsp.Sources.Roon;
using LuxDsp.Transports.Raat;
using LuxDsp.Transports.SlimProto;
using LuxDsp.Ui;
using LuxHPA.Api.Json;
using LuxHPA.Common.Database;
using LuxHPA.Protocol.Discovery;
using LuxHPA.Web.Hosting;

// The log starts before the rest of the configuration, so that a failed start reaches its file
ServerLog serverLog = ServerLog.Install(Environment.GetEnvironmentVariable("LUXDSP_LOG_FILE"));
ILogger logger = serverLog.CreateLogger("LuxDsp");
try
{
    StartupConfig config = StartupConfig.FromEnvironment();
    try
    {
        Directory.CreateDirectory(config.DataDirectory);
    }
    catch (Exception error)
    {
        if (error is not IOException && error is not UnauthorizedAccessException)
            throw;
        throw new InvalidOperationException($"create data directory {config.DataDirectory}: {error.Message}", error);
    }

    SqliteDatabase database = new SqliteDatabase(Path.Combine(config.DataDirectory, "luxdsp.sqlite3"));
    try
    {
        await new EngineSchema().ApplyAsync(database);
        await new ServerSchema().ApplyAsync(database);
    }
    catch (SqliteException error)
    {
        throw new InvalidOperationException($"open SQLite database {database.Path}: {error.Message}", error);
    }
    SessionStore sessions = await SessionStore.LoadAsync(database);
    ServerLogLevelStore logLevel = new ServerLogLevelStore(database);
    await serverLog.RestoreLevelAsync(logLevel);
    RemoteAccessStore remoteAccess = new RemoteAccessStore(database);
    bool passwordSet = await remoteAccess.PasswordHashAsync() is not null;
    if (!passwordSet || await remoteAccess.TotpSecretAsync() is null)
    {
        logger.LogWarning(
            "the login through the proxy stays closed until the password and the second factor are set from the home network password={Password}",
            passwordSet ? "set" : "missing");
    }

    WebApplicationBuilder builder = PageServer.CreateBuilder(args, config.Bind);
    builder.Logging.ClearProviders().SetMinimumLevel(LogLevel.Trace).AddProvider(serverLog);
    // A path that is not a file of the build stays a path of the API or a page: no fallback looks for files added after
    // the build
    builder.Configuration["DisableStaticAssetNotFoundRuntimeFallback"] = "true";
    builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = ApiJson.BodyLimit);
    // The time the services have to stop after the HTTP server
    TimeSpan serviceShutdown = TimeSpan.FromSeconds(10);
    builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = serviceShutdown);

    if (OperatingSystem.IsWindows())
        WindowsErrorMode.FailCriticalErrors();
    Task<SoxEngine> verified = SoxEngine.VerifyAsync(config.SoxPath, serverLog.CreateLogger(typeof(SoxEngine).FullName!), CancellationToken.None);
    Task<VulkanEngine> probed = VulkanEngine.ProbeAsync(config.SoxPath, config.DataDirectory, verified, serverLog.CreateLogger(typeof(VulkanEngine).FullName!), CancellationToken.None);
    SoxEngine engine = await verified;
    VulkanEngine vulkan = await probed;
    if (vulkan.Problem is not null)
        logger.LogInformation("the Vulkan engine is unavailable path={Path} problem={Problem}", vulkan.Path, vulkan.Problem);
    if (engine.CpuReferenceProblem is not null)
    {
        logger.LogInformation(
            "the CPU reference computation is unavailable path={Path} problem={Problem}",
            engine.Path,
            engine.CpuReferenceProblem);
    }
    if (!engine.Ready)
    {
        logger.LogError(
            "SoX failed startup verification; audio pipelines are disabled path={Path} problems={Problems}",
            engine.Path,
            string.Join("; ", engine.Problems));
    }

    builder.Services.AddSingleton(config);
    builder.Services.AddSingleton(serverLog);
    builder.Services.AddSingleton(database);
    builder.Services.AddSingleton(logLevel);
    builder.Services.AddSingleton<SetupStateStore>();
    builder.Services.AddSingleton(engine);
    builder.Services.AddSingleton(vulkan);
    // The sources of the server, one provider per kind, each with the transports it uses; built before the settings,
    // which only take the sources they register
    SlimProtoTransport slimProto = new SlimProtoTransport(serverLog.CreateLogger(typeof(SlimProtoTransport).FullName!));
    RaatDeviceStore raatDevices = new RaatDeviceStore(database);
    Guid serverId = await raatDevices.ReadServerIdAsync(CancellationToken.None);
    RaatTransport raat = new RaatTransport(
        serverId,
        raatDevices,
        serverLog.CreateLogger(typeof(RaatTransport).FullName!));
    LmsRadioSourceStore radioSources = new LmsRadioSourceStore(database);
    ISourceProvider[] sourceProviders =
    [
        new LmsSourceProvider(slimProto, radioSources, serverLog.CreateLogger(typeof(LmsPlayerControl).FullName!)),
        new RoonSourceProvider(slimProto, raat, new RoonDeviceRecordStore(database), serverLog.CreateLogger(typeof(RoonPlayerControl).FullName!)),
        new OpenSubsonicSourceProvider(serverLog.CreateLogger(typeof(OpenSubsonicSourceProvider).FullName!)),
        new JellyfinSourceProvider(serverLog.CreateLogger(typeof(JellyfinSourceProvider).FullName!)),
        new PlexSourceProvider(serverLog.CreateLogger(typeof(PlexSourceProvider).FullName!)),
    ];
    foreach (ISourceProvider provider in sourceProviders)
        builder.Services.AddSingleton(provider);
    builder.Services.AddSingleton<ISourceApi, LmsSourceApi>();
    builder.Services.AddSingleton<ISourceApi, RoonSourceApi>();
    builder.Services.AddSingleton<ISourceApi, OpenSubsonicSourceApi>();
    // The id of LuxDSP among the devices of a Jellyfin server and of a Plex account
    string deviceId = serverId.ToString("N");
    builder.Services.AddSingleton<ISourceApi>(new JellyfinSourceApi(sourceProviders, deviceId));
    builder.Services.AddSingleton<ISourceApi>(new PlexSourceApi(sourceProviders, new PlexAccess(deviceId)));
    builder.Services.AddSingleton<SourceApis>();
    SourceSettingsRecords[] sourceRecords =
    [
        new LmsSourceSettingsRecords(database),
        new RoonSourceSettingsRecords(database),
        new OpenSubsonicSourceSettingsRecords(database),
        new JellyfinSourceSettingsRecords(database, deviceId),
        new PlexSourceSettingsRecords(database, deviceId),
    ];
    SettingsStore settings = await SettingsStore.LoadAsync(database, sourceProviders, sourceRecords);
    if (settings.Current.Source is null)
        logger.LogWarning("no music server configured; the players connect but cannot play until one is set");
    builder.Services.AddSingleton(settings);
    ImpulseLibrary library = new ImpulseLibrary(database, config.DataDirectory, engine, logger);
    ProfileRepository profiles = new ProfileRepository(database, library);
    builder.Services.AddSingleton(library);
    builder.Services.AddSingleton(profiles);
    ResponseAnalyzer analyzer = new ResponseAnalyzer(profiles, library, serverLog.CreateLogger(typeof(ResponseAnalyzer).FullName!));
    builder.Services.AddSingleton(analyzer);
    // The source is a service of the server, there once the server is built: a player registers only after that
    SourceHost? sources = null;
    PlayerRegistry players = new PlayerRegistry(
        database,
        () => sources!.Active?.VolumeCurve,
        serverLog.CreateLogger(typeof(PlayerRegistry).FullName!),
        serverLog.KeepPlayerLines);
    builder.Services.AddSingleton(players);
    builder.Services.AddSingleton(
        new ConversionChecks(players, profiles, vulkan, serverLog.CreateLogger(typeof(ConversionChecks).FullName!)));
    builder.Services.AddSingleton(new OutputConfigChecks(players, serverLog.CreateLogger(typeof(OutputConfigChecks).FullName!)));
    builder.Services.AddSingleton(
        await AuthService.CreateAsync(sessions, remoteAccess, serverLog.CreateLogger(typeof(AuthService).FullName!)));
    builder.Services.AddSingleton<CircuitSecret>();
    builder.Services.AddSingleton<LocalNetworks>();
    builder.Services.AddPageKeys(config.DataDirectory, "LuxDSP");
    // The session also authenticates the connection of the pages' circuits, whose user carries it
    builder.Services.AddAuthentication(SessionAuthentication.SchemeName)
        .AddScheme<AuthenticationSchemeOptions, SessionAuthentication>(SessionAuthentication.SchemeName, null);
    builder.Services.AddAuthorization();
    builder.Services.AddSignalR()
        .AddJsonProtocol(json => json.PayloadSerializerOptions = ApiJsonContext.Relaxed.Options);
    builder.Services.AddSingleton<WaveformFeed>();
    builder.Services.AddHostedService(services => services.GetRequiredService<WaveformFeed>());
    builder.Services.AddSingleton<LiveFeed>();
    builder.Services.AddHostedService(services => services.GetRequiredService<LiveFeed>());
    builder.Services.AddSingleton<SourceHost>();
    builder.Services.AddHostedService(services => services.GetRequiredService<SourceHost>());
    builder.Services.AddSingleton<PlayerFeed>();
    builder.Services.AddHostedService(services => services.GetRequiredService<PlayerFeed>());
    builder.Services.AddHostedService(_ =>
        new DiscoveryResponder(config.Bind, DiscoverRequest.Port, serverLog.CreateLogger(typeof(DiscoveryResponder).FullName!)));
    builder.Services.AddSingleton<ImageCache>();
    builder.Services.AddAdmin(config);
    PlayerTransport transport = new PlayerTransport(
        players,
        config.PlayerHeartbeatInterval,
        config.PlayerTimeout,
        PlayerTransport.SessionGrace,
        serverLog.CreateLogger(typeof(PlayerTransport).FullName!));
    WebApplication app = builder.Build();
    sources = app.Services.GetRequiredService<SourceHost>();

    // The origin is decided on the connection, before the headers of the proxy replace its address
    app.UseMiddleware<OriginGate>();
    ForwardedHeadersOptions forwarded = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        ForwardLimit = 1,
    };
    forwarded.KnownProxies.Clear();
    forwarded.KnownIPNetworks.Clear();
    foreach (System.Net.IPNetwork proxy in config.TrustedProxies)
        forwarded.KnownIPNetworks.Add(proxy);
    app.UseForwardedHeaders(forwarded);
    // The session scheme is the default one, so the authentication runs for every request; here it runs after the origin
    app.UseAuthentication();
    app.UseWebSockets();
    app.UseRouting();
    app.UseRequestLocalization();
    app.UseWhen(
        context => context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase, out PathString route)
            && route.Value is not null && route.Value.Length > 1,
        api => api.UseMiddleware<ApiErrorMiddleware>());
    app.UseWhen(
        context => context.Request.Path.StartsWithSegments("/_blazor", StringComparison.OrdinalIgnoreCase)
            || context.Request.Path.StartsWithSegments("/hubs/live", StringComparison.OrdinalIgnoreCase),
        connections => connections.UseMiddleware<LongConnections>());
    app.UseAuthorization();
    app.UseAntiforgery();
    RouteGroupBuilder api = app.MapGroup("/api");
    RouteGroupBuilder session = api.MapGroup(string.Empty).AddEndpointFilter<SessionFilter>();
    HealthEndpoints.Map(api);
    AuthEndpoints.Map(api, session);
    SetupEndpoints.Map(api, session);
    ControlEndpoints.Map(session);
    app.Services.GetRequiredService<SourceApis>().Map(session);
    PlayerEndpoints.Map(session);
    PlayerControlEndpoints.Map(session);
    ConversionEndpoints.Map(session);
    OutputConfigEndpoints.Map(session);
    ProfileEndpoints.Map(api, session);
    ResponseEndpoints.Map(session);
    FirEndpoints.Map(session);
    RemoteAccessEndpoints.Map(session);
    PlayerConnectionEndpoints.Map(app, transport);
    app.MapHub<LiveHub>("/hubs/live");
    app.MapStaticAssets();
    RazorComponentsEndpointConventionBuilder pages = app.MapRazorComponents<App>()
        .AddInteractiveServerRenderMode()
        .AddAdditionalAssemblies(typeof(Routes).Assembly);
    // The pages answer GET and HEAD, another method 405; the connection of their circuits keeps its own methods
    pages.Add(endpoint =>
    {
        if (endpoint.Metadata.OfType<ComponentTypeMetadata>().Any())
            endpoint.Metadata.Add(new HttpMethodMetadata([HttpMethods.Get, HttpMethods.Head]));
    });

    await app.StartAsync();
    logger.LogInformation("LuxDSP server listening address={Address}", config.Bind);

    if (config.ExitOnStdinClose)
        app.StopWithStandardInput(logger);

    // Each service stops the server when it ends
    using CancellationTokenSource shutdown = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping);
    Task playerService = Task.Run(async () =>
    {
        try
        {
            await transport.RunAsync(shutdown.Token);
        }
        finally
        {
            app.Lifetime.StopApplication();
        }
    });
    PlaybackService playback = new PlaybackService(
        players,
        profiles,
        library,
        analyzer,
        engine,
        vulkan,
        () => sources.Active,
        settings.Playback,
        serverLog.CreateLogger(typeof(PlaybackService).FullName!));
    Task playbackService = Task.Run(async () =>
    {
        try
        {
            await playback.RunAsync(shutdown.Token);
        }
        finally
        {
            app.Lifetime.StopApplication();
        }
    });
    await app.WaitForShutdownAsync();
    await shutdown.CancelAsync();
    try
    {
        await Task.WhenAll(playerService, playbackService).WaitAsync(serviceShutdown);
    }
    catch (TimeoutException)
    {
        throw new InvalidOperationException("player and playback services shutdown timed out");
    }
    return 0;
}
catch (Exception error)
{
    logger.LogError("the server stopped: {Error}", error.Message);
    await Console.Error.WriteLineAsync($"Error: {error.Message}");
    return 1;
}
