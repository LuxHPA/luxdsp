// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Localization;
using LuxDsp.Ui.Localization;
using LuxHPA.Api.Client;
using System.Globalization;
using System.Net;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The texts shown for a failed request, built from the resources of the interface: the server sends a code and the
/// values of the failure, never a text
/// </summary>
public static class ApiErrorText
{
    #region Public methods

    /// <summary>
    /// The message for a failed request: the text of an expired session, else the text of its code and values, else
    /// <paramref name="fallback"/>
    /// </summary>
    /// <param name="localizer">The texts of the interface</param>
    /// <param name="error">What the request threw</param>
    /// <param name="fallback">The text when the server sent no code; <c>errors.generic</c> when absent</param>
    /// <returns>The message</returns>
    public static string ApiErrorMessage(this IStringLocalizer<Strings> localizer, Exception error, string? fallback = null)
    {
        if (error is ApiException api)
        {
            if (api.Status == HttpStatusCode.Unauthorized)
                return localizer["errors.sessionExpired"];
            if (api.Code is not null)
                return localizer.ErrorText(api.Code, api.Parameters);
        }
        return fallback ?? localizer["errors.generic"];
    }

    /// <summary>
    /// The text of an error code and its values. A code with a <c>reason</c> takes the text of the reason,
    /// <c>errors.codes.&lt;code&gt;.&lt;reason&gt;</c>, else the one of the code, <c>errors.codes.&lt;code&gt;</c>; a
    /// code that begins with the kind of its source takes the text without the kind too, which the sources share. An
    /// unknown code takes <c>errors.unknownCode</c>. A <c>{name}</c> in the text is the value of that name: a number
    /// in the format of the interface, a <c>field</c> by its label, the name of an <c>impulse</c> as it is
    /// </summary>
    /// <param name="localizer">The texts of the interface</param>
    /// <param name="code">The code of the failure</param>
    /// <param name="parameters">The values of the failure, written in the invariant culture</param>
    /// <returns>The text</returns>
    public static string ErrorText(this IStringLocalizer<Strings> localizer, string code, IReadOnlyDictionary<string, string>? parameters)
    {
        string? reason = parameters?.GetValueOrDefault("reason");
        string shared = code[(code.IndexOf('_') + 1)..];
        string[] keys = reason is null ? [code, shared] : [$"{code}.{reason}", $"{shared}.{reason}", code, shared];
        LocalizedString? text = keys
            .Select(key => localizer["errors.codes." + key])
            .FirstOrDefault(found => !found.ResourceNotFound);
        if (text is null)
            return localizer["errors.unknownCode", code];

        string result = text.Value;
        foreach (KeyValuePair<string, string> parameter in parameters ?? new Dictionary<string, string>())
        {
            string shown = parameter.Value;
            LocalizedString? label = parameter.Key == "field" ? localizer["errors.fields." + parameter.Value] : null;
            if (label is not null && !label.ResourceNotFound)
            {
                shown = label.Value;
            }
            // The name of an impulse is text, even when it reads as a number
            else if (parameter.Key != "impulse" && double.TryParse(parameter.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            {
                shown = number.ToString("#,0.####", CultureInfo.CurrentCulture);
            }
            result = result.Replace("{" + parameter.Key + "}", shown, StringComparison.Ordinal);
        }
        return result;
    }

    /// <summary>
    /// Whether an error is a failed request: an error answer of the server, one that is not the expected model or a
    /// transport failure
    /// </summary>
    /// <param name="error">What the request threw</param>
    /// <returns><see langword="true"/> for a failed request</returns>
    public static bool IsRequestFailure(this Exception error) => error is ApiException || error is HttpRequestException;

    /// <summary>
    /// Whether the same request can succeed when sent again: the network or the server failed, not the request
    /// </summary>
    /// <param name="error">What the request threw</param>
    /// <returns><see langword="true"/> for a transport failure or an error status of the server</returns>
    public static bool IsRetryable(this Exception error) =>
        error is HttpRequestException || (error is ApiException api && api.Status >= HttpStatusCode.InternalServerError);

    /// <summary>
    /// The stable code of the error body of a failed request
    /// </summary>
    /// <param name="error">What the request threw</param>
    /// <returns>The code, or <see langword="null"/></returns>
    public static string? ApiErrorCode(this Exception error) => (error as ApiException)?.Code;

    #endregion
}
