using Microsoft.Extensions.Primitives;
using LuxDsp.Engine;
using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Players;
using LuxDsp.Server.Settings;
using LuxHPA.Api.Json;
using LuxHPA.Common.BaseModels;
using LuxHPA.Protocol;
using LuxHPA.Protocol.Messages;
using System.Globalization;
using LogLevel = LuxHPA.Protocol.Messages.LogLevel;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The players: the connected ones, the registered ones and their removal, profile assignment, and the log and log
/// level of a connected player
/// </summary>
public static class PlayerEndpoints
{
    #region Public methods

    /// <summary>
    /// Maps the routes of the players
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    public static void Map(RouteGroupBuilder session)
    {
        session.MapGetAndHead("/players", (PlayerRegistry players, SettingsStore settings, VulkanEngine vulkan) =>
            TypedResults.Json(
                players.Snapshot(settings.Current.Engine.Backend, vulkan).Select(PlayerModels.ToModel).ToList(),
                ApiJsonContext.Relaxed.ListPlayerStatus));

        session.MapGetAndHead("/registered-players", async (HttpContext http, PlayerRegistry players) =>
            TypedResults.Json(
                (await players.RegisteredAsync(http.RequestAborted)).Select(PlayerModels.ToModel).ToList(),
                ApiJsonContext.Relaxed.ListRegisteredPlayer));

        session.MapDelete("/players/{id}", ForgetAsync);
        session.MapPut("/players/{id}/profile", AssignProfileAsync);
        session.MapGetAndHead("/players/{id}/logs", GetLogsAsync);
        session.MapPut("/players/{id}/log-level", SetLogLevelAsync);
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
    /// The log lines of a connected player after a sequence, read from the player itself. A field of the query that
    /// is unknown, repeated or not valid is refused, in the order of the query, and the limit range after them
    /// </summary>
    /// <param name="id">The id of the player</param>
    /// <param name="http">The request</param>
    /// <param name="players">The registry of the players</param>
    /// <returns>The page of lines</returns>
    private static async Task<IResult> GetLogsAsync(string id, HttpContext http, PlayerRegistry players)
    {
        ulong after = 0;
        uint maxLines = ProtocolLimits.MaxLogLines;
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
                    if (!uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out maxLines))
                        throw ApiError.BadField(name);
                    break;
                default:
                    throw ApiError.BadField(name);
            }
        }
        if (maxLines == 0 || maxLines > ProtocolLimits.MaxLogLines)
            throw ApiError.BadRequest(new ErrorParameter("field", "limit"), new ErrorParameter("min", 1), new ErrorParameter("max", ProtocolLimits.MaxLogLines));

        (LogReply? reply, LogExchangeError? error) = await players.ExchangeLogsAsync(id, new LogQuery.Lines(after, maxLines), http.RequestAborted);
        if (reply?.Message is not ControlMessage.LogLines lines)
        {
            if (error is LogExchangeError failed)
                throw LogExchangeFailure(failed);
            throw ApiError.Internal();
        }
        List<M.PlayerLogLine> page = new List<M.PlayerLogLine>(lines.Lines.Count);
        foreach (LogLine line in lines.Lines)
        {
            page.Add(new M.PlayerLogLine(
                line.Sequence.Value,
                line.PlayerJiffies,
                reply.UnixMsOf(line.PlayerJiffies),
                EnumModels.Map<LogLevel, M.PlayerLogLevel>(line.Level),
                line.Component,
                line.Message));
        }
        return TypedResults.Json(new M.PlayerLogPage(id, page, lines.LatestSequence.Value), ApiJsonContext.Relaxed.PlayerLogPage);
    }

    /// <summary>
    /// Sets the log level of a connected player, once the player confirms it
    /// </summary>
    /// <param name="id">The id of the player</param>
    /// <param name="http">The request</param>
    /// <param name="players">The registry of the players</param>
    /// <returns>The level the player applied</returns>
    private static async Task<IResult> SetLogLevelAsync(string id, HttpContext http, PlayerRegistry players)
    {
        LogLevel level = EnumModels.Map<M.PlayerLogLevel, LogLevel>((await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.PlayerLogLevelChange)).Level);
        (LogReply? reply, LogExchangeError? error) = await players.ExchangeLogsAsync(id, new LogQuery.Level(level), http.RequestAborted);
        if (error is LogExchangeError failed)
            throw LogExchangeFailure(failed);
        if (reply!.Message is not ControlMessage.LogLevelApplied applied || applied.Level != level)
            throw ApiError.Internal();
        return TypedResults.Json(
            new M.PlayerLogLevelView(id, EnumModels.Map<LogLevel, M.PlayerLogLevel>(applied.Level)),
            ApiJsonContext.Relaxed.PlayerLogLevelView);
    }

    /// <summary>
    /// The API error of a log request without an answer
    /// </summary>
    /// <param name="error">Why the request has no answer</param>
    /// <returns>The failure of the request</returns>
    private static ApiError LogExchangeFailure(LogExchangeError error)
    {
        switch (error)
        {
            case LogExchangeError.NotConnected:
                return ApiError.NotFound("connected_player");
            case LogExchangeError.Busy:
                return ApiError.Unavailable("player_busy");
            default:
                return new ApiError(StatusCodes.Status504GatewayTimeout, "player_timeout");
        }
    }

    #endregion
}
