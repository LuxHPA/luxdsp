// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.SignalR.Client;
using LuxHPA.Api.Client;

namespace LuxDsp.Server.Admin;

/// <summary>
/// The retries of <see cref="LiveRetry"/> for the connection of SignalR
/// </summary>
public sealed class LiveRetryPolicy : IRetryPolicy
{
    #region Public methods

    /// <inheritdoc />
    public TimeSpan? NextRetryDelay(RetryContext retryContext) =>
        LiveRetry.IsRefusal(retryContext.RetryReason) ? null : LiveRetry.Delay(retryContext.PreviousRetryCount);

    #endregion
}
