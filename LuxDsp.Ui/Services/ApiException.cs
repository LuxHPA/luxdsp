// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace LuxDsp.Ui.Services;

/// <summary>
/// A request the server answered with an error status, or with a body that is not the expected model
/// </summary>
public sealed class ApiException : Exception
{
    #region Constructor

    /// <summary>
    /// Builds the exception of an answer
    /// </summary>
    /// <param name="status">The status of the answer</param>
    /// <param name="error">The error body of the answer, when it has one</param>
    /// <param name="malformed">Why the body of a successful answer could not be read</param>
    public ApiException(HttpStatusCode status, ErrorBody? error, JsonException? malformed = null)
        : base(error?.Code ?? malformed?.Message ?? $"The server answered {(int)status}", malformed)
    {
        this.Status = status;
        this.Code = error?.Code;
        this.Parameters = error?.Params;
        this.Issues = error?.Issues ?? [];
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// The value of <paramref name="response"/>, or the <see cref="ApiException"/> of its error status or of a body that
    /// is not <typeparamref name="T"/>
    /// </summary>
    /// <typeparam name="T">The model of the body</typeparam>
    /// <param name="response">A response of the API</param>
    /// <param name="cancellationToken">Cancels the read</param>
    /// <returns>The body</returns>
    internal static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await EnsureSuccessAsync(response, cancellationToken);
        try
        {
            return await response.Content.ReadFromJsonAsync(UiJson.Info<T>(), cancellationToken)
                ?? throw new JsonException($"The server answered null for {typeof(T).Name}");
        }
        catch (JsonException malformed)
        {
            throw new ApiException(response.StatusCode, null, malformed);
        }
    }

    /// <summary>
    /// Throws the <see cref="ApiException"/> of an error status, with the error body when the server wrote one
    /// </summary>
    /// <param name="response">A response of the API</param>
    /// <param name="cancellationToken">Cancels the read</param>
    /// <returns>A task that completes when the status is a success</returns>
    internal static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        ErrorEnvelope? envelope;
        try
        {
            envelope = await response.Content.ReadFromJsonAsync(UiJson.Info<ErrorEnvelope>(), cancellationToken);
        }
        catch (JsonException)
        {
            // A proxy or the host can answer without the error body of the API
            envelope = null;
        }
        throw new ApiException(response.StatusCode, envelope?.Error);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The status of the answer
    /// </summary>
    public HttpStatusCode Status { get; }

    /// <summary>
    /// The stable code of the error, when the answer has an error body
    /// </summary>
    public string? Code { get; }

    /// <summary>
    /// The values of the error body the text of the failure is built from, when the answer has them
    /// </summary>
    public IReadOnlyDictionary<string, string>? Parameters { get; }

    /// <summary>
    /// The conversion issues the error body lists
    /// </summary>
    public IReadOnlyList<ConversionIssue> Issues { get; }

    #endregion
}
