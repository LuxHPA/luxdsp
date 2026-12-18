// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Players;
using LuxDsp.Server.Settings;
using LuxHPA.Api.Json;

namespace LuxDsp.Server.Api;

/// <summary>
/// The conversion of each player: read, check a draft and save
/// </summary>
public static class ConversionEndpoints
{
    #region Public methods

    /// <summary>
    /// Maps the routes of the conversion of a player
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    public static void Map(RouteGroupBuilder session)
    {
        session.MapGetAndHead("/players/{id}/conversion", async (
            string id,
            HttpContext http,
            ConversionChecks conversions,
            SettingsStore settings) =>
        {
            ConversionContext context = await conversions.ContextAsync(id, http.RequestAborted);
            return TypedResults.Json(
                (await conversions.EvaluateAsync(id, context, context.Conversion, settings.Current.Engine.Backend)).ToModel(),
                ApiJsonContext.Relaxed.ConversionView);
        });

        // The options and issues of a draft, without saving it
        session.MapPost("/players/{id}/conversion/check", async (
            string id,
            HttpContext http,
            ConversionChecks conversions,
            SettingsStore settings) =>
        {
            PlayerConversion draft = (await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.PlayerConversion)).ToDomain();
            ConversionContext context = await conversions.ConnectedContextAsync(id, http.RequestAborted);
            return TypedResults.Json(
                (await conversions.EvaluateAsync(id, context, draft, settings.Current.Engine.Backend)).ToModel(),
                ApiJsonContext.Relaxed.ConversionView);
        });

        // Saves a conversion without issues; a connected player switches the playing track to it
        session.MapPut("/players/{id}/conversion", async (
            string id,
            HttpContext http,
            ConversionChecks conversions,
            SettingsStore settings) =>
        {
            PlayerConversion conversion = (await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.PlayerConversion)).ToDomain();
            ConversionContext context = await conversions.ConnectedContextAsync(id, http.RequestAborted);
            ConversionView view = await conversions.EvaluateAsync(id, context, conversion, settings.Current.Engine.Backend);
            if (view.Issues.Count > 0)
                throw ApiError.WithIssues("invalid_conversion", view.Issues);
            await conversions.SaveAsync(view, http.RequestAborted);
            return TypedResults.Json(view.ToModel(), ApiJsonContext.Relaxed.ConversionView);
        });
    }

    #endregion
}
