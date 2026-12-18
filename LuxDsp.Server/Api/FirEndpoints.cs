// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Primitives;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Profiles;
using LuxHPA.Api.Json;
using LuxHPA.Common.BaseModels;
using System.Globalization;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The FIR impulse library: impulses, their variants, the generation of missing rates and the response of a
/// variant
/// </summary>
public static class FirEndpoints
{
    #region Public methods

    /// <summary>
    /// Maps the routes of the FIR impulse library
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    public static void Map(RouteGroupBuilder session)
    {
        session.MapGetAndHead("/fir-impulses", async (ImpulseLibrary library) =>
            TypedResults.Json((await library.ListAsync()).Select(FirModels.ToModel).ToList(), ApiJsonContext.Relaxed.ListFirImpulse));

        // The file is the body, and its description the query
        session.MapPost("/fir-impulses", async (HttpContext http, ImpulseLibrary library) =>
        {
            Dictionary<string, string> query = Query(http, "name", "filename", "format", "sample_rate_hz");
            string name = query.GetValueOrDefault("name") ?? throw ApiError.BadField("name");
            Upload upload = UploadOf(query);
            byte[] body = await ApiJson.ReadBytesAsync(http, ImpulseLibrary.MaxUploadBytes);
            return TypedResults.Json(
                (await library.CreateAsync(name, upload, body, http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.FirImpulse,
                statusCode: StatusCodes.Status201Created);
        });

        session.MapPatch("/fir-impulses/{id}", async (string id, HttpContext http, ImpulseLibrary library) =>
        {
            M.ImpulseUpdate update = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.ImpulseUpdate);
            if (update.ChannelMap?.Contains(null!) == true)
                throw ApiJson.ShapeError(new ErrorParameter("field", "channel_map"));
            ImpulseUpdate change = new ImpulseUpdate { Name = update.Name, ChannelMap = update.ChannelMap?.Select(FirModels.ToDomain).ToList() };
            return TypedResults.Json(
                (await library.UpdateAsync(id, change, PipelineFormat.OutputChannels)).ToModel(),
                ApiJsonContext.Relaxed.FirImpulse);
        });

        session.MapDelete("/fir-impulses/{id}", async (string id, ImpulseLibrary library) =>
        {
            await library.DeleteAsync(id);
            return TypedResults.NoContent();
        });

        session.MapPost("/fir-impulses/{id}/variants", async (string id, HttpContext http, ImpulseLibrary library) =>
        {
            Upload upload = UploadOf(Query(http, "filename", "format", "sample_rate_hz"));
            byte[] body = await ApiJson.ReadBytesAsync(http, ImpulseLibrary.MaxUploadBytes);
            return TypedResults.Json(
                (await library.AddVariantAsync(id, upload, body, http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.FirImpulse,
                statusCode: StatusCodes.Status201Created);
        });

        session.MapDelete("/fir-impulses/{id}/variants/{rate}", async (string id, string rate, ImpulseLibrary library) =>
        {
            if (!uint.TryParse(rate, NumberStyles.None, CultureInfo.InvariantCulture, out uint sampleRateHz))
                throw ApiError.BadField("rate");
            await library.DeleteVariantAsync(id, sampleRateHz);
            return TypedResults.NoContent();
        });

        session.MapGetAndHead("/fir-impulses/{id}/variants/{rate}/response", GetVariantResponseAsync);

        session.MapGetAndHead("/fir-impulses/{id}/missing-rates", async (string id, ImpulseLibrary library) =>
            TypedResults.Json(new M.SampleRates(await library.MissingRatesAsync(id)), ApiJsonContext.Relaxed.SampleRates));

        session.MapPost("/fir-impulses/{id}/generate", async (string id, HttpContext http, ImpulseLibrary library) =>
        {
            M.SampleRates request = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.SampleRates);
            return TypedResults.Json(
                (await library.GenerateAsync(id, request.SampleRatesHz, http.RequestAborted)).ToModel(),
                ApiJsonContext.Relaxed.FirImpulse);
        });
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The response of the variant at <paramref name="rate"/>: on its own grid, or on the one the query gives with
    /// all of <c>minimum_hz</c>, <c>maximum_hz</c> and <c>points</c>
    /// </summary>
    /// <param name="id">The id of the impulse</param>
    /// <param name="rate">The <c>{rate}</c> segment of the route</param>
    /// <param name="http">The request</param>
    /// <param name="library">The impulse library</param>
    /// <returns>The response of every channel of the variant</returns>
    private static async Task<IResult> GetVariantResponseAsync(string id, string rate, HttpContext http, ImpulseLibrary library)
    {
        if (!uint.TryParse(rate, NumberStyles.None, CultureInfo.InvariantCulture, out uint sampleRateHz))
            throw ApiError.BadField("rate");
        Dictionary<string, string> query = Query(http, "minimum_hz", "maximum_hz", "points");
        Grid? grid = null;
        if (query.Count == 3)
        {
            if (!double.TryParse(query["minimum_hz"], NumberStyles.Float, CultureInfo.InvariantCulture, out double minimumHz))
                throw ApiError.BadField("minimum_hz");
            if (!double.TryParse(query["maximum_hz"], NumberStyles.Float, CultureInfo.InvariantCulture, out double maximumHz))
                throw ApiError.BadField("maximum_hz");
            if (!ulong.TryParse(query["points"], NumberStyles.None, CultureInfo.InvariantCulture, out ulong points))
                throw ApiError.BadField("points");
            grid = new Grid(minimumHz, maximumHz, points);
        }
        else if (query.Count != 0)
        {
            throw ApiError.BadField("grid");
        }
        return TypedResults.Json(
            (await library.VariantResponseAsync(id, sampleRateHz, grid, http.RequestAborted)).ToModel(),
            ApiJsonContext.Relaxed.VariantResponse);
    }

    /// <summary>
    /// The query string of <paramref name="http"/>: 400 for a field not in <paramref name="fields"/> or given twice
    /// </summary>
    /// <param name="http">The request</param>
    /// <param name="fields">The fields the route accepts</param>
    /// <returns>The value of each field of the query</returns>
    private static Dictionary<string, string> Query(HttpContext http, params string[] fields)
    {
        Dictionary<string, string> query = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, StringValues> entry in http.Request.Query)
        {
            string field = entry.Key;
            if (!fields.Contains(field, StringComparer.Ordinal) || entry.Value.Count != 1)
                throw ApiError.BadField(field);
            query[field] = entry.Value[0] ?? string.Empty;
        }
        return query;
    }

    /// <summary>
    /// The file described by the query of an upload
    /// </summary>
    /// <param name="query">The query of the request</param>
    /// <returns>The name, the format and the sample rate of the file</returns>
    private static Upload UploadOf(Dictionary<string, string> query)
    {
        string filename = query.GetValueOrDefault("filename") ?? throw ApiError.BadField("filename");
        UploadFormat format;
        switch (query.GetValueOrDefault("format") ?? throw ApiError.BadField("format"))
        {
            case "text":
                format = UploadFormat.Text;
                break;
            case "wav":
                format = UploadFormat.Wav;
                break;
            default:
                throw ApiError.BadField("format");
        }
        uint? rate = null;
        if (query.TryGetValue("sample_rate_hz", out string? text))
        {
            if (!uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint hz))
                throw ApiError.BadField("sample_rate_hz");
            rate = hz;
        }
        return new Upload(filename, format, rate);
    }

    #endregion
}
