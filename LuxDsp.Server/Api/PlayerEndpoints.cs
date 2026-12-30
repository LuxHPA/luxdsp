// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Primitives;
using LuxDsp.Engine;
using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Players;
using LuxDsp.Server.Live;
using LuxDsp.Server.Logging;
using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxHPA.Api.Json;
using LuxHPA.Common.BaseModels;
using LuxHPA.Protocol;
using LuxHPA.Protocol.Messages;
using System.Globalization;
using LogLevel = LuxHPA.Protocol.Messages.LogLevel;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The players: the connected ones, the registered ones and their removal, profile assignment, the log lines the server
/// keeps of each player, the log level saved for it and the privacy of its zone
/// </summary>
public static class PlayerEndpoints
{
    #region Constants

    /// <summary>
    /// The most lines of a page of a player's log
    /// </summary>
    private const int LogPage = 200;

    #endregion

    #region Public methods

    /// <summary>
    /// Maps the routes of the players
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    public static void Map(RouteGroupBuilder session)
    {
        session.MapGetAndHead("/players", (PlayerRegistry players, SettingsStore settings, VulkanEngine vulkan, WaveformFeed waveforms) =>
            TypedResults.Json(
                players.Snapshot(settings.Current.Engine.Backend, vulkan).Select(player => player.ToModel(waveforms.Of(player.Id))).ToList(),
                ApiJsonContext.Relaxed.ListPlayerStatus));

        session.MapGetAndHead("/registered-players", async (HttpContext http, PlayerRegistry players) =>
            TypedResults.Json(
                (await players.RegisteredAsync(http.RequestAborted)).Select(PlayerModels.ToModel).ToList(),
                ApiJsonContext.Relaxed.ListRegisteredPlayer));

        session.MapDelete("/players/{id}", ForgetAsync);
        session.MapPut("/players/{id}/profile", AssignProfileAsync);
        session.MapGetAndHead("/players/{id}/logs", GetLogs);
        session.MapGetAndHead("/players/{id}/log-level", GetLogLevelAsync);
        session.MapPut("/players/{id}/log-level", SetLogLevelAsync);
        session.MapGetAndHead("/players/{id}/private-zone", (string id, SourceHost sources) => TypedResults.Json(
            new M.PrivateZoneView(id, (sources.Active as IPrivateZoneSource)?.IsPrivate(id)),
            ApiJsonContext.Relaxed.PrivateZoneView));
        session.MapPut("/players/{id}/private-zone", SetPrivateZoneAsync);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Removes a player that is not connected, with its identity and its settings: it registers again as new when it
    /// connects
    /// </summary>
    /// <param name="id">The id of the player</param>
    /// <param name="http">The request</param>
    /// <param name="players">The registry of the players</param>
    /// <returns>No content</returns>
    private static async Task<IResult> ForgetAsync(string id, HttpContext http, PlayerRegistry players)
    {
        switch (await players.ForgetAsync(id, http.RequestAborted))
        {
            case ForgetError.NotFound:
                throw ApiError.NotFound("player");
            case ForgetError.Connected:
                throw new ApiError(StatusCodes.Status409Conflict, "player_connected");
            default:
                return TypedResults.NoContent();
        }
    }

    /// <summary>
    /// Assigns a profile to a player, or clears it with null, after checking that its conversion fits the player
    /// </summary>
    /// <param name="id">The id of the player</param>
    /// <param name="http">The request</param>
    /// <param name="players">The registry of the players</param>
    /// <param name="conversions">The checks of the conversions</param>
    /// <param name="settings">The stored settings</param>
    /// <returns>The assignment and whether the player applies it now</returns>
    private static async Task<IResult> AssignProfileAsync(
        string id,
        HttpContext http,
        PlayerRegistry players,
        ConversionChecks conversions,
        SettingsStore settings)
    {
        M.AssignmentRequest assignment = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.AssignmentRequest);
        if (assignment.ProfileId is string profileId)
        {
            ConversionContext context = await conversions.ContextAsync(id, http.RequestAborted);
            List<Issue> issues = await conversions.AssignmentIssuesAsync(context, profileId, settings.Current.Engine.Backend);
            if (issues.Count > 0)
                throw ApiError.WithIssues("invalid_assignment", issues);
        }
        (long? revision, bool active, AssignmentError? error) = await players.AssignProfileAsync(id, assignment.ProfileId, http.RequestAborted);
        if (error == AssignmentError.PlayerNotFound || error == AssignmentError.ProfileNotFound)
            throw ApiError.Unprocessable("invalid_assignment");
        return TypedResults.Json(
            new M.ProfileAssignmentResponse(id, assignment.ProfileId, revision, active ? "pending_apply" : "offline"),
            ApiJsonContext.Relaxed.ProfileAssignmentResponse);
    }

    /// <summary>
    /// The log lines the server keeps of a player, as <c>/logs</c> takes its query: <c>after</c> a sequence, at most
    /// <c>limit</c>, at a <c>level</c> or more severe, the <c>newest</c> ones. A field that is unknown, repeated or
    /// not valid is refused, in the order of the query
    /// </summary>
    /// <param name="id">The id of the player</param>
    /// <param name="http">The request</param>
    /// <param name="log">The log of the server, which keeps the lines of the players</param>
    /// <returns>The page of lines</returns>
    private static IResult GetLogs(string id, HttpContext http, ServerLog log)
    {
        ulong after = 0;
        int limit = LogPage;
        M.PlayerLogLevel level = M.PlayerLogLevel.Debug;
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
                    if (parsed == 0 || parsed > LogPage)
                        throw ApiError.BadRequest(new ErrorParameter("field", "limit"), new ErrorParameter("min", 1), new ErrorParameter("max", LogPage));
                    limit = (int)parsed;
                    break;
                case "level":
                    M.PlayerLogLevel? parsedLevel = null;
                    foreach (M.PlayerLogLevel candidate in Enum.GetValues<M.PlayerLogLevel>())
                    {
                        if (candidate.ToString().ToLowerInvariant() == value)
                            parsedLevel = candidate;
                    }
                    if (parsedLevel is null)
                        throw ApiError.BadField(name);
                    level = parsedLevel.Value;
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
        return TypedResults.Json(log.PlayerLines(id, after, limit, level, newest), ApiJsonContext.Relaxed.PlayerLogPage);
    }

    /// <summary>
    /// The log level saved for a registered player
    /// </summary>
    /// <param name="id">The id of the player</param>
    /// <param name="http">The request</param>
    /// <param name="players">The registry of the players</param>
    /// <returns>The saved level</returns>
    private static async Task<IResult> GetLogLevelAsync(string id, HttpContext http, PlayerRegistry players)
    {
        if (await players.LogLevelAsync(id, http.RequestAborted) is not LogLevel level)
            throw ApiError.NotFound("player");
        return TypedResults.Json(
            new M.PlayerLogLevelView(id, EnumModels.Map<LogLevel, M.PlayerLogLevel>(level)),
            ApiJsonContext.Relaxed.PlayerLogLevelView);
    }

    /// <summary>
    /// Saves the log level of a registered player, which applies at once when it is connected and at each of its
    /// connections
    /// </summary>
    /// <param name="id">The id of the player</param>
    /// <param name="http">The request</param>
    /// <param name="players">The registry of the players</param>
    /// <returns>The saved level</returns>
    private static async Task<IResult> SetLogLevelAsync(string id, HttpContext http, PlayerRegistry players)
    {
        M.PlayerLogLevel level = (await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.PlayerLogLevelChange)).Level;
        if (!await players.SetLogLevelAsync(id, EnumModels.Map<M.PlayerLogLevel, LogLevel>(level), http.RequestAborted))
            throw ApiError.NotFound("player");
        return TypedResults.Json(new M.PlayerLogLevelView(id, level), ApiJsonContext.Relaxed.PlayerLogLevelView);
    }

    /// <summary>
    /// Makes the zone of a connected player private or not in its music server, which stops its playback
    /// </summary>
    /// <param name="id">The id of the player</param>
    /// <param name="http">The request</param>
    /// <param name="sources">The source of the players</param>
    /// <returns>The zone</returns>
    private static async Task<IResult> SetPrivateZoneAsync(string id, HttpContext http, SourceHost sources)
    {
        bool isPrivate = (await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.PrivateZoneChange)).Private;
        if ((sources.Active as IPrivateZoneSource)?.SetPrivate(id, isPrivate) != true)
            throw new ApiError(StatusCodes.Status409Conflict, "player_disconnected");
        return TypedResults.Json(new M.PrivateZoneView(id, isPrivate), ApiJsonContext.Relaxed.PrivateZoneView);
    }

    #endregion
}
