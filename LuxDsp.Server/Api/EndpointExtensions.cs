// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Server.Api;

/// <summary>
/// The route mappings the endpoint classes share
/// </summary>
public static class EndpointExtensions
{
    #region Public methods

    /// <summary>
    /// Maps a read route: <c>HEAD</c> answers like <c>GET</c>, with the headers only
    /// </summary>
    /// <param name="endpoints">The group the route belongs to</param>
    /// <param name="pattern">The route pattern</param>
    /// <param name="handler">The handler of the route</param>
    /// <returns>The builder of the route</returns>
    public static RouteHandlerBuilder MapGetAndHead(this IEndpointRouteBuilder endpoints, string pattern, Delegate handler) =>
        endpoints.MapMethods(pattern, [HttpMethods.Get, HttpMethods.Head], handler);

    /// <summary>
    /// Answers 405 to the methods <paramref name="pattern"/> does not map. Without it a sibling route with a
    /// parameter in place of the literal segment would take the request
    /// </summary>
    /// <param name="endpoints">The group the route belongs to</param>
    /// <param name="pattern">The route pattern</param>
    /// <param name="mapped">The methods the pattern maps</param>
    public static void MapOtherMethodsNotAllowed(this IEndpointRouteBuilder endpoints, string pattern, params string[] mapped) =>
        endpoints.MapMethods(
            pattern,
            new string[] { HttpMethods.Get, HttpMethods.Head, HttpMethods.Post, HttpMethods.Put, HttpMethods.Delete, HttpMethods.Patch, HttpMethods.Options }
                .Except(mapped),
            () => TypedResults.StatusCode(StatusCodes.Status405MethodNotAllowed));

    #endregion
}
