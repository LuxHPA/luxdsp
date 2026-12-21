// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Players;
using LuxHPA.Api;
using LuxHPA.Api.Json;

namespace LuxDsp.Server.Api;

/// <summary>
/// The name and the output configuration of each player LuxDSP configures: read, check a draft and save
/// </summary>
public static class OutputConfigEndpoints
{
    #region Public methods

    /// <summary>
    /// Maps the routes of the output configuration of a player
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    public static void Map(RouteGroupBuilder session)
    {
        session.MapGetAndHead("/players/{id}/output-config", async (string id, HttpContext http, OutputConfigChecks checks) =>
            TypedResults.Json((await checks.ViewAsync(id, http.RequestAborted)).ToModel(), ApiJsonContext.Relaxed.OutputConfigView));

        // The choices and issues of a draft, without saving it
        session.MapPost("/players/{id}/output-config/check", async (string id, HttpContext http, OutputConfigChecks checks) =>
        {
            OutputConfigDraft draft = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.OutputConfigDraft);
            return TypedResults.Json(
                (await checks.CheckAsync(id, draft.Name, draft.Config.ToDomain(), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.OutputConfigView);
        });

        // Sends a configuration without issues to the player and saves it once the player applies it
        session.MapPut("/players/{id}/output-config", async (string id, HttpContext http, OutputConfigChecks checks) =>
        {
            OutputConfigDraft draft = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.OutputConfigDraft);
            return TypedResults.Json(
                (await checks.SaveAsync(id, draft.Name, draft.Config.ToDomain(), http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.OutputConfigView);
        });
    }

    #endregion
}
