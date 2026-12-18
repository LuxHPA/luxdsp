// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.SignalR.Client;
using System.Net;

namespace LuxDsp.Server.Admin;

/// <summary>
/// Retries without end, after 0, 1, 2 and 5 seconds and then every 10; a refused session stops the retries
/// </summary>
public sealed class LiveRetryPolicy : IRetryPolicy
{
    #region Static fields

    /// <summary>
    /// The waits before the first attempts
    /// </summary>
    private static readonly TimeSpan[] s_firstDelays =
        [TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    /// <summary>
    /// The wait before each attempt after the first ones
    /// </summary>
    private static readonly TimeSpan s_steadyDelay = TimeSpan.FromSeconds(10);

    #endregion

    #region Public methods

    /// <summary>
    /// The wait before the next attempt
    /// </summary>
    /// <param name="previousAttempts">The attempts made so far</param>
    /// <returns>The wait</returns>
    public static TimeSpan Delay(long previousAttempts) =>
        previousAttempts < s_firstDelays.Length ? s_firstDelays[previousAttempts] : s_steadyDelay;

    /// <summary>
    /// Whether <paramref name="error"/> is the refusal of the session by the server
    /// </summary>
    /// <param name="error">The error that ended a connection or a start</param>
    /// <returns>Whether the server refused the session</returns>
    public static bool IsRefusal(Exception? error) =>
        error is HttpRequestException request && request.StatusCode == HttpStatusCode.Unauthorized;

    /// <inheritdoc/>
    public TimeSpan? NextRetryDelay(RetryContext retryContext) =>
        IsRefusal(retryContext.RetryReason) ? null : Delay(retryContext.PreviousRetryCount);

    #endregion
}
