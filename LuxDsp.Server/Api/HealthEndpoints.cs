// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using LuxDsp.Server.Settings;
using LuxHPA.Api;
using LuxHPA.Api.Json;

namespace LuxDsp.Server.Api;

/// <summary>
/// The public health route
/// </summary>
public static class HealthEndpoints
{
    #region Public methods

    /// <summary>
    /// Maps the health route: the problems of the engine, and <c>no_source</c> while no music server is configured
    /// </summary>
    /// <param name="api">The group of the public routes</param>
    public static void Map(RouteGroupBuilder api) =>
        api.MapGetAndHead("/health", (SoxEngine engine, SettingsStore settings) => TypedResults.Json(
            new HealthResponse(
                "ok",
                engine.Ready,
                engine.Ready ? null : [.. engine.Problems.Select(problem => problem.ToModel())],
                settings.Current.Source is null ? "no_source" : null),
            ApiJsonContext.Relaxed.HealthResponse));

    #endregion
}
