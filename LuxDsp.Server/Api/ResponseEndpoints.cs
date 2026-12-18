// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Profiles;
using LuxHPA.Api;
using LuxHPA.Api.Json;
using LuxHPA.Common.BaseModels;
using System.Text;

namespace LuxDsp.Server.Api;

/// <summary>
/// The frequency response of an unsaved profile document, or of one of its elements
/// </summary>
public static class ResponseEndpoints
{
    #region Constants

    /// <summary>
    /// Longest <c>request_id</c> of an analysis, in bytes
    /// </summary>
    private const int MaxRequestIdBytes = 128;

    #endregion

    #region Static fields

    /// <summary>
    /// Longest time one analysis may take
    /// </summary>
    private static readonly TimeSpan s_analysisTimeout = TimeSpan.FromSeconds(10);

    #endregion

    #region Public methods

    /// <summary>
    /// Maps the route of the response analysis
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    public static void Map(RouteGroupBuilder session)
    {
        session.MapPost("/profiles/response", async (HttpContext http, ResponseAnalyzer analyzer) =>
        {
            ResponseRequest request = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.ResponseRequest, ProfileEndpoints.DocumentBodyLimit);
            if (Encoding.UTF8.GetByteCount(request.RequestId) > MaxRequestIdBytes)
                throw ApiError.BadRequest(new ErrorParameter("field", "request_id"), new ErrorParameter("max", MaxRequestIdBytes));
            Grid? grid = null;
            if (request.Grid is not null)
            {
                grid = new Grid(request.Grid.MinimumHz, request.Grid.MaximumHz, request.Grid.Points);
                if (!grid.Valid())
                    throw ApiError.Unprocessable("response_analysis_failed");
            }

            // The analysis stops when the client disconnects or the time runs out; past the time its outcome is
            // dropped
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
            timeout.CancelAfter(s_analysisTimeout);
            DocumentAnalysis? result = null;
            try
            {
                result = await analyzer.AnalyzeDocumentAsync(
                    request.Document.ToDomain(),
                    request.Scope.ToDomain(),
                    request.AnalysisRateHz,
                    grid,
                    timeout.Token);
            }
            catch (Exception)
            {
                if (!(timeout.IsCancellationRequested && !http.RequestAborted.IsCancellationRequested))
                    throw;
            }
            if ((timeout.IsCancellationRequested && !http.RequestAborted.IsCancellationRequested) || result is null)
                throw ApiError.Unprocessable("response_timeout", new ErrorParameter("seconds", s_analysisTimeout.TotalSeconds));
            return TypedResults.Json(result.ToModel(request.RequestId), ApiJsonContext.Relaxed.ProfileResponse);
        });
    }

    #endregion
}
