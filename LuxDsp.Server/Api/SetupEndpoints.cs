// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Data;
using LuxDsp.Server.Security;
using LuxHPA.Api;
using LuxHPA.Api.Json;

namespace LuxDsp.Server.Api;

/// <summary>
/// The first-start state
/// </summary>
public static class SetupEndpoints
{
    #region Public methods

    /// <summary>
    /// Maps the routes of the first-start state
    /// </summary>
    /// <param name="api">The group of the public routes</param>
    /// <param name="session">The group of the routes that need a session</param>
    public static void Map(RouteGroupBuilder api, RouteGroupBuilder session)
    {
        api.MapGetAndHead("/setup", async (HttpContext http, SetupStateStore setup) =>
        {
            bool completed = await setup.IsCompletedAsync(http.RequestAborted);
            return TypedResults.Json(new SetupState(http.Origin() == RequestOrigin.Proxy, !completed), ApiJsonContext.Relaxed.SetupState);
        });

        session.MapPut("/setup/wizard", async (HttpContext http, SetupStateStore setup) =>
        {
            await setup.CompleteAsync(http.RequestAborted);
            return TypedResults.NoContent();
        });
    }

    #endregion
}
