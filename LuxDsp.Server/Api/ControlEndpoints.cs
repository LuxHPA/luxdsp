// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Primitives;
using LuxDsp.Engine;
using LuxDsp.Server.Configuration;
using LuxDsp.Server.Data;
using LuxDsp.Server.Logging;
using LuxDsp.Server.Security;
using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources;
using LuxHPA.Api;
using LuxHPA.Api.Json;
using LuxHPA.Common.BaseModels;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Reflection;
using SourceSettings = LuxDsp.Sources.SourceSettings;

namespace LuxDsp.Server.Api;

/// <summary>
/// Runtime settings, system and engine status and the server log
/// </summary>
public static class ControlEndpoints
{
    #region Constants

    /// <summary>
    /// Lines returned by one read of the server log when no limit is given, and the largest limit
    /// </summary>
    private const int ServerLogPage = 200;

    #endregion

    #region Static fields

    /// <summary>
    /// How long the reachability check of a source waits for the connection
    /// </summary>
    private static readonly TimeSpan s_sourceCheckTimeout = TimeSpan.FromSeconds(3);

    #endregion

    #region Public methods

    /// <summary>
    /// Maps the routes of the settings, the system, the engines and the logs
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    public static void Map(RouteGroupBuilder session)
    {
        session.MapGetAndHead("/settings", (SettingsStore settings, SourceApis sources) =>
            TypedResults.Json(settings.Current.ToModel(sources), ApiJsonContext.Relaxed.RuntimeSettings));

        session.MapPut("/settings", UpdateSettingsAsync);

        // Opens a TCP connection to the stream of a source, saved or not, and closes it: a name takes the addresses it
        // resolves to, tried in turn
        session.MapPost("/settings/source-check", async (HttpContext http) =>
        {
            SourceCheckRequest check = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.SourceCheckRequest);
            if (Uri.CheckHostName(check.Host) == UriHostNameType.Unknown)
                throw ApiError.BadField("host");
            if (check.Port == 0)
                throw ApiError.BadField("port");
            Stopwatch started = Stopwatch.StartNew();
            string? error = null;
            using (Socket socket = new Socket(SocketType.Stream, ProtocolType.Tcp))
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted))
            {
                timeout.CancelAfter(s_sourceCheckTimeout);
                try
                {
                    await socket.ConnectAsync(check.Host, check.Port, timeout.Token);
                }
                catch (SocketException exception)
                {
                    error = ConnectionError(exception.SocketErrorCode);
                }
                catch (OperationCanceledException)
                {
                    if (http.RequestAborted.IsCancellationRequested)
                        throw;
                    error = "timeout";
                }
            }
            return TypedResults.Json(
                new SourceCheck(check.Host, check.Port, error is null, error, (ulong)started.ElapsedMilliseconds),
                ApiJsonContext.Relaxed.SourceCheck);
        });

        // What the installation fixed at start: version, address, timeouts, engine
        session.MapGetAndHead("/system", (HttpContext http, StartupConfig config, SoxEngine engine, VulkanEngine vulkan, IEnumerable<ISourceProvider> sources) =>
            TypedResults.Json(
                new SystemInfo(
                    typeof(ControlEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion,
                    config.Bind,
                    (ulong)config.PlayerHeartbeatInterval.TotalMilliseconds,
                    (ulong)config.PlayerTimeout.TotalMilliseconds,
                    http.Origin() == RequestOrigin.Proxy,
                    engine.ToModel(),
                    vulkan.ToModel(),
                    [
                        .. sources.Select(source => new SourceInfo(
                            source.Kind, source.Name, [.. source.Transports.Select(transport => transport.Kind)])),
                    ]),
                ApiJsonContext.Relaxed.SystemInfo));

        // Probes both engines again; the pipelines and the settings keep using the results of startup
        session.MapPost("/engine/verify", async (
            HttpContext http,
            StartupConfig config,
            SoxEngine engine,
            VulkanEngine vulkan,
            IHostApplicationLifetime lifetime,
            ILogger<SoxEngine> soxLog,
            ILogger<VulkanEngine> vulkanLog) =>
        {
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
            Task<SoxEngine> verified = SoxEngine.VerifyAsync(engine.Path, soxLog, stop.Token);
            Task<VulkanEngine> probed = VulkanEngine.ProbeAsync(vulkan.Path, config.DataDirectory, verified, vulkanLog, stop.Token);
            return TypedResults.Json(new EngineCheck((await verified).ToModel(), (await probed).ToModel()), ApiJsonContext.Relaxed.EngineCheck);
        });

        session.MapGetAndHead("/logs", GetServerLog);

        session.MapGetAndHead("/log-level", (ServerLog log) =>
            TypedResults.Json(new LogLevelView(log.Level), ApiJsonContext.Relaxed.LogLevelView));

        session.MapPut("/log-level", async (HttpContext http, ServerLog log, ServerLogLevelStore store) =>
        {
            LogLevelChange change = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.LogLevelChange);
            await log.SaveLevelAsync(store, change.Level);
            return TypedResults.Json(new LogLevelView(change.Level), ApiJsonContext.Relaxed.LogLevelView);
        });
    }

    /// <summary>
    /// The answer of a save of the settings, which goes to the log too
    /// </summary>
    /// <param name="saved">The settings saved</param>
    /// <param name="sources">The sources, which map the settings of their kind</param>
    /// <param name="logger">The log of the saves</param>
    /// <returns>The model of the settings</returns>
    public static LuxHPA.Api.RuntimeSettings Saved(
        Settings.RuntimeSettings saved, SourceApis sources, ILogger<SettingsStore> logger)
    {
        // The settings of the source may hold its credentials: only its kind goes to the log
        logger.LogInformation(
            "settings saved revision={Revision} source={Source} max_pipelines={MaxPipelines} backend={Backend} multi_threaded={MultiThreaded} buffer_samples={BufferSamples}",
            saved.Revision,
            saved.Source?.Kind ?? "none",
            saved.MaxPipelines,
            saved.Engine.Backend,
            saved.Engine.MultiThreaded,
            saved.Engine.BufferSamples);
        return saved.ToModel(sources);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Saves the runtime settings of the body. A Vulkan profile or the CPU reference computation is saved only once
    /// the startup checks have run it
    /// </summary>
    /// <param name="http">The request</param>
    /// <param name="settings">The stored settings</param>
    /// <param name="sources">The sources, which map the settings of their kind</param>
    /// <param name="engine">The verified SoX engine</param>
    /// <param name="vulkan">The probe of the Vulkan engine</param>
    /// <param name="logger">The log of the saves</param>
    /// <returns>The saved settings</returns>
    private static async Task<IResult> UpdateSettingsAsync(
        HttpContext http,
        SettingsStore settings,
        SourceApis sources,
        SoxEngine engine,
        VulkanEngine vulkan,
        ILogger<SettingsStore> logger)
    {
        SettingsUpdate update = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.SettingsUpdate);

        Backend backend = update.Engine.Backend.ToDomain();
        if (backend != settings.Current.Engine.Backend)
        {
            try
            {
                switch (backend)
                {
                    case VulkanBackend vulkanBackend:
                        vulkan.EnsureAvailable(vulkanBackend.Profile);
                        break;
                    case CpuReferenceBackend:
                        engine.EnsureCpuReference();
                        break;
                }
            }
            catch (InvalidOperationException)
            {
                throw ApiError.Unprocessable("invalid_settings");
            }
        }

        Settings.RuntimeSettings saved = await settings.UpdateAsync(current =>
        {
            SourceSettings source = sources.ToDomain(update.Source, current.Source);
            return new Settings.RuntimeSettings(update.Revision, source, update.MaxPipelines, update.Engine.ToDomain());
        });
        return TypedResults.Json(Saved(saved, sources, logger), ApiJsonContext.Relaxed.RuntimeSettings);
    }

    /// <summary>
    /// The lines of the server log the query asks for: <c>after</c> a sequence, at most <c>limit</c>, at a
    /// <c>level</c> or more severe, of a <c>player</c>, the <c>newest</c> ones. A field that is unknown, repeated or
    /// not valid is refused, in the order of the query
    /// </summary>
    /// <param name="http">The request</param>
    /// <param name="log">The server log</param>
    /// <returns>The page of lines</returns>
    private static IResult GetServerLog(HttpContext http, ServerLog log)
    {
        ulong after = 0;
        int limit = ServerLogPage;
        ServerLogLevel level = ServerLogLevel.Debug;
        string? player = null;
        bool newest = false;
        foreach (KeyValuePair<string, StringValues> field in http.Request.Query)
        {
            string name = field.Key;
            if (field.Value.Count != 1)
                throw ApiError.BadField(name);
            string value = field.Value[0]!;
            switch (name)
            {
                case "after":
                    if (!ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out after))
                        throw ApiError.BadField(name);
                    break;
                case "limit":
                    if (!ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsed))
                        throw ApiError.BadField(name);
                    if (parsed == 0 || parsed > ServerLogPage)
                        throw ApiError.BadRequest(new ErrorParameter("field", "limit"), new ErrorParameter("min", 1), new ErrorParameter("max", ServerLogPage));
                    limit = (int)parsed;
                    break;
                case "level":
                    ServerLogLevel? parsedLevel = null;
                    foreach (ServerLogLevel candidate in Enum.GetValues<ServerLogLevel>())
                    {
                        if (candidate.ToString().ToLowerInvariant() == value)
                            parsedLevel = candidate;
                    }
                    if (parsedLevel is null)
                        throw ApiError.BadField(name);
                    level = parsedLevel.Value;
                    break;
                case "player":
                    player = value;
                    break;
                case "newest":
                    if (value != "true" && value != "false")
                        throw ApiError.BadField(name);
                    newest = value == "true";
                    break;
                default:
                    throw ApiError.BadField(name);
            }
        }
        return TypedResults.Json(log.Lines(after, limit, level, player, newest), ApiJsonContext.Relaxed.ServerLogPage);
    }

    /// <summary>
    /// The code of a connection that failed with <paramref name="error"/>
    /// </summary>
    /// <param name="error">The error of the socket</param>
    /// <returns>The code the client tells the failure by</returns>
    private static string ConnectionError(SocketError error)
    {
        switch (error)
        {
            case SocketError.ConnectionRefused:
                return "connection_refused";
            case SocketError.HostUnreachable:
            case SocketError.NetworkUnreachable:
            case SocketError.HostNotFound:
            case SocketError.NoData:
                return "unreachable";
            case SocketError.TimedOut:
                return "timeout";
            default:
                return "connection_failed";
        }
    }

    #endregion
}
