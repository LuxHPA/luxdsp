// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Engine;
using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxHPA.Api;
using LuxHPA.Api.Json;
using LuxHPA.Common.BaseModels;

namespace LuxDsp.Server.Api;

/// <summary>
/// Writes the failures of the <c>/api</c> routes in the JSON body of the API: the <see cref="ApiError"/> a handler or a
/// filter throws, the <see cref="EngineError"/> of the engine, the <see cref="ControlException"/> of the control of the
/// music server, a route that does not exist (404), a method a route does not support (405) and any other exception
/// (500)
/// </summary>
public sealed class ApiErrorMiddleware
{
    #region Fields

    /// <summary>
    /// The rest of the pipeline
    /// </summary>
    private readonly RequestDelegate _next;

    /// <summary>
    /// The log of the unexpected failures and of the failures of the control
    /// </summary>
    private readonly ILogger<ApiErrorMiddleware> _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the middleware
    /// </summary>
    /// <param name="next">The rest of the pipeline</param>
    /// <param name="logger">The log of the unexpected failures</param>
    public ApiErrorMiddleware(RequestDelegate next, ILogger<ApiErrorMiddleware> logger)
    {
        this._next = next;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Runs the rest of the pipeline and writes the failure it ends with
    /// </summary>
    /// <param name="context">The request</param>
    public async Task InvokeAsync(HttpContext context)
    {
        ApiError error;
        try
        {
            // Routing has run: without an endpoint the path is not an API route
            if (context.GetEndpoint() is null)
                throw ApiError.NotFound("api_endpoint");
            await this._next(context);

            // The endpoint routing answers an unsupported method with a bare 405
            if (context.Response.StatusCode != StatusCodes.Status405MethodNotAllowed || context.Response.HasStarted)
                return;
            error = new ApiError(StatusCodes.Status405MethodNotAllowed, "method_not_allowed");
        }
        catch (ApiError thrown)
        {
            error = thrown;
        }
        catch (EngineError thrown)
        {
            error = new ApiError(
                thrown.Outcome switch
                {
                    EngineOutcome.BadRequest => StatusCodes.Status400BadRequest,
                    EngineOutcome.NotFound => StatusCodes.Status404NotFound,
                    EngineOutcome.Conflict => StatusCodes.Status409Conflict,
                    EngineOutcome.Unprocessable => StatusCodes.Status422UnprocessableEntity,
                    _ => StatusCodes.Status500InternalServerError,
                },
                thrown.Code,
                thrown.Parameters);
        }
        catch (SettingsUpdateException thrown)
        {
            error = thrown.Conflict ? ApiError.Conflict() : ApiError.Unprocessable("invalid_settings");
        }
        catch (ControlException thrown)
        {
            // The client gets the code; the reason of the music server stays in the log
            this._logger.LogLimited(
                LogLevel.Warning, $"{context.Request.Method} {context.Request.Path} control error={thrown.Message}",
                $"{context.Request.Method} {context.Request.Path} control error={thrown.Message}");
            error = thrown.Kind switch
            {
                ControlErrorKind.NotFound => new ApiError(StatusCodes.Status404NotFound, CodedError.NotFoundCode),
                ControlErrorKind.NotSupported => ApiError.Unprocessable("not_supported"),
                ControlErrorKind.Unavailable => ApiError.Unavailable("control_unavailable"),
                ControlErrorKind.PlaylistExists => new ApiError(StatusCodes.Status409Conflict, "playlist_exists"),
                _ => new ApiError(StatusCodes.Status502BadGateway, "control_failed"),
            };
        }
        catch (Exception exception)
        {
            if (context.RequestAborted.IsCancellationRequested)
                throw;
            this._logger.LogLimited(
                LogLevel.Error, $"{context.Request.Method} {context.Request.Path} failed: {exception.GetType().Name}",
                $"{context.Request.Method} {context.Request.Path} failed", exception);
            error = ApiError.Internal();
        }

        if (context.Response.HasStarted)
            return;
        context.Response.StatusCode = error.Status;
        await context.Response.WriteAsJsonAsync(
            new ErrorEnvelope(new ErrorBody(error.Code, error.Parameters, error.Issues.Count == 0 ? null : error.Issues.ToModels())),
            ApiJsonContext.Relaxed.ErrorEnvelope);
    }

    #endregion
}
