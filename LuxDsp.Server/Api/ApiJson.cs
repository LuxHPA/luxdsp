// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;
using LuxHPA.Common.BaseModels;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace LuxDsp.Server.Api;

/// <summary>
/// Reads the JSON bodies of the API requests with the status codes of the API
/// </summary>
public static class ApiJson
{
    #region Constants

    /// <summary>
    /// Largest request body of the routes that set no limit of their own
    /// </summary>
    public const long BodyLimit = 64 * 1024;

    #endregion

    #region Public methods

    /// <summary>
    /// The body of <paramref name="context"/> as <typeparamref name="T"/>: 415 without a JSON content type,
    /// 413 over <paramref name="limit"/> bytes, 400 for malformed JSON and 422 for a document of the wrong shape
    /// </summary>
    /// <typeparam name="T">The type of the document</typeparam>
    /// <param name="context">The request</param>
    /// <param name="type">The JSON type information of <typeparamref name="T"/></param>
    /// <param name="limit">The largest body, in bytes</param>
    /// <returns>The body</returns>
    public static async Task<T> ReadAsync<T>(HttpContext context, JsonTypeInfo<T> type, long limit = BodyLimit) =>
        Deserialize(await ReadJsonAsync(context, limit), type);

    /// <summary>
    /// The body of <paramref name="context"/> once it is known to be JSON: 415 without a JSON content type,
    /// 413 over <paramref name="limit"/> bytes and 400 for malformed JSON
    /// </summary>
    /// <param name="context">The request</param>
    /// <param name="limit">The largest body, in bytes</param>
    /// <returns>The JSON document of the body</returns>
    public static async Task<byte[]> ReadJsonAsync(HttpContext context, long limit = BodyLimit)
    {
        bool isJson = MediaTypeHeaderValue.TryParse(context.Request.ContentType, out MediaTypeHeaderValue? mediaType)
            && mediaType.Type.Equals("application", StringComparison.OrdinalIgnoreCase)
            && (mediaType.SubType.Equals("json", StringComparison.OrdinalIgnoreCase)
                || mediaType.Suffix.Equals("json", StringComparison.OrdinalIgnoreCase));
        if (!isJson)
            throw new ApiError(StatusCodes.Status415UnsupportedMediaType, CodedError.InvalidRequestCode);

        byte[] body = await ReadBytesAsync(context, limit);
        try
        {
            JsonDocument.Parse(body).Dispose();
        }
        catch (JsonException)
        {
            throw ApiError.BadRequest();
        }
        return body;
    }

    /// <summary>
    /// The JSON <paramref name="body"/> as <typeparamref name="T"/>: 422 for a document of the wrong shape
    /// </summary>
    /// <typeparam name="T">The type of the document</typeparam>
    /// <param name="body">The JSON document</param>
    /// <param name="type">The JSON type information of <typeparamref name="T"/></param>
    /// <returns>The document as <typeparamref name="T"/></returns>
    public static T Deserialize<T>(byte[] body, JsonTypeInfo<T> type)
    {
        try
        {
            return JsonSerializer.Deserialize(body, type) ?? throw new JsonException("the body is null");
        }
        catch (Exception exception)
        {
            if (exception is not JsonException && exception is not NotSupportedException)
                throw;
            throw ShapeError();
        }
    }

    /// <summary>
    /// The 422 of a JSON body whose document does not have the shape of the target type
    /// </summary>
    /// <param name="parameters">What the client can tell of the document, such as the <c>field</c> that is wrong</param>
    /// <returns>The 422 failure</returns>
    public static ApiError ShapeError(params ErrorParameter[] parameters) =>
        new ApiError(StatusCodes.Status422UnprocessableEntity, CodedError.InvalidRequestCode, parameters);

    /// <summary>
    /// The body of <paramref name="context"/>, whatever its content type: 413 over <paramref name="limit"/> bytes
    /// </summary>
    /// <param name="context">The request</param>
    /// <param name="limit">The largest body, in bytes</param>
    /// <returns>The body</returns>
    /// <remarks>
    /// The limit is counted here rather than by Kestrel, which closes the connection on a body over its limit. The
    /// 413 thrown here leaves the connection open: Kestrel drains the rest of the body after the response, and the
    /// client that is still sending it reads the 413
    /// </remarks>
    public static async Task<byte[]> ReadBytesAsync(HttpContext context, long limit)
    {
        IHttpMaxRequestBodySizeFeature size = context.Features.GetRequiredFeature<IHttpMaxRequestBodySizeFeature>();
        if (!size.IsReadOnly)
            size.MaxRequestBodySize = null;
        ApiError tooLarge = new ApiError(StatusCodes.Status413PayloadTooLarge, CodedError.InvalidRequestCode, new ErrorParameter("max_bytes", limit));
        if (context.Request.ContentLength > limit)
            throw tooLarge;

        using MemoryStream body = new MemoryStream();
        byte[] buffer = new byte[64 * 1024];
        int read;
        while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) > 0)
        {
            if (body.Length + read > limit)
                throw tooLarge;
            body.Write(buffer, 0, read);
        }
        return body.ToArray();
    }

    #endregion
}
