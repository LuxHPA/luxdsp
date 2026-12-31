// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using LuxDsp.Server.Configuration;
using LuxDsp.Server.Data;
using LuxDsp.Server.Logging;
using LuxDsp.Server.Security;
using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources;
using LuxDsp.Sources.Queue;
using LuxHPA.Api;
using LuxHPA.Api.Json;
using LuxHPA.Common.BaseModels;
using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using SourceSettings = LuxDsp.Sources.SourceSettings;

namespace LuxDsp.Server.Api;

/// <summary>
/// Runtime settings, system and engine status and the server log
/// </summary>
public static class ControlEndpoints
{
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

        session.MapPost("/settings/source-check", async (HttpContext http, SettingsStore settings) =>
            TypedResults.Json(
                await CheckSourceAsync(
                    await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.SourceCheckRequest),
                    settings.Current.Source,
                    http.RequestAborted),
                ApiJsonContext.Relaxed.SourceCheck));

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

    /// <summary>
    /// Checks that something listens at the address of a source, saved or not. The saved server at the address is
    /// looked for at its other addresses too.
    /// </summary>
    /// <param name="check">The address</param>
    /// <param name="stored">The stored source; <see langword="null"/> without one</param>
    /// <param name="cancellationToken">Stops the check</param>
    /// <returns>The outcome, with the failure at the address of the request</returns>
    /// <exception cref="ApiError">The host or the port is not valid</exception>
    public static async Task<SourceCheck> CheckSourceAsync(
        SourceCheckRequest check, SourceSettings? stored, CancellationToken cancellationToken)
    {
        if (Uri.CheckHostName(check.Host) == UriHostNameType.Unknown)
            throw ApiError.BadField("host");
        if (check.Port == 0)
            throw ApiError.BadField("port");

        IReadOnlyList<Uri> others = stored is MusicServerSettings server
            && server.Address.DnsSafeHost == check.Host && server.Address.Port == check.Port
            ? server.OtherAddresses
            : [];
        Stopwatch started = Stopwatch.StartNew();
        string? error = await ConnectAsync(check.Host, check.Port, cancellationToken);
        foreach (Uri other in others)
        {
            if (error is null)
                break;
            started.Restart();
            if (await ConnectAsync(other.DnsSafeHost, other.Port, cancellationToken) is null)
                error = null;
        }
        return new SourceCheck(check.Host, check.Port, error is null, error, (ulong)started.ElapsedMilliseconds);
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
            return current with
            {
                Revision = update.Revision,
                Source = source,
                MaxPipelines = update.MaxPipelines,
                Engine = update.Engine.ToDomain(),
            };
        });
        return TypedResults.Json(Saved(saved, sources, logger), ApiJsonContext.Relaxed.RuntimeSettings);
    }

    /// <summary>
    /// The lines of the server log the query asks for: <c>after</c> a sequence, at most <c>limit</c>, at a
    /// <c>level</c> or more severe, of a <c>player</c>, the <c>newest</c> ones
    /// </summary>
    /// <param name="http">The request</param>
    /// <param name="log">The server log</param>
    /// <returns>The page of lines</returns>
    private static IResult GetServerLog(HttpContext http, ServerLog log)
    {
        LogQuery<ServerLogLevel> query = LogQuery<ServerLogLevel>.Read(http.Request.Query, ServerLogLevel.Debug, true);
        return TypedResults.Json(log.Lines(query.After, query.Limit, query.Level, query.Player, query.Newest), ApiJsonContext.Relaxed.ServerLogPage);
    }

    /// <summary>
    /// Opens a TCP connection to a host, where a name takes the addresses it resolves to, tried in turn, and closes it
    /// </summary>
    /// <param name="host">The host</param>
    /// <param name="port">The port</param>
    /// <param name="cancellationToken">Abandons the connection</param>
    /// <returns>The code of the failure; <see langword="null"/> once connected</returns>
    private static async Task<string?> ConnectAsync(string host, int port, CancellationToken cancellationToken)
    {
        using Socket socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(s_sourceCheckTimeout);
        try
        {
            await socket.ConnectAsync(host, port, timeout.Token);
            return null;
        }
        catch (SocketException exception)
        {
            return ConnectionError(exception.SocketErrorCode);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
                throw;
            return "timeout";
        }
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
