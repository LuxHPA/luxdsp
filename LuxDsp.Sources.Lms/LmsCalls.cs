// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Net;
using System.Text.Json;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The requests of the control to LMS over JSON-RPC, each run with its failures as <see cref="ControlException"/>
/// </summary>
internal sealed class LmsCalls
{
    #region Constants

    /// <summary>
    /// The items of a page of a list read at most at a time
    /// </summary>
    public const int MaxPage = 200;

    #endregion

    #region Fields

    /// <summary>
    /// The state of the connection of the control, which tells a request LMS did not answer from LMS out of reach
    /// </summary>
    private readonly Watch<ControlState> _state;

    #endregion

    #region Constructor

    /// <summary>
    /// Runs the requests of <paramref name="rpc"/> while the control is in <paramref name="state"/>
    /// </summary>
    /// <param name="rpc">The JSON-RPC interface</param>
    /// <param name="state">The state of the connection of the control</param>
    public LmsCalls(LmsRpcClient rpc, Watch<ControlState> state)
    {
        this.Rpc = rpc;
        this._state = state;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Runs a request to LMS, its failures as <see cref="ControlException"/>
    /// </summary>
    /// <param name="call">The request</param>
    /// <param name="cancellationToken">Stops the request</param>
    public async Task CallAsync(Func<CancellationToken, Task> call, CancellationToken cancellationToken)
    {
        await this.CallAsync(
            async token =>
            {
                await call(token);
                return true;
            },
            cancellationToken);
    }

    /// <summary>
    /// Runs a request to LMS that answers, its failures as <see cref="ControlException"/>: refused credentials and a
    /// request not answered while Cometd is not connected make LMS unavailable, any other failure of the request a
    /// failed request
    /// </summary>
    /// <typeparam name="T">The type of the answer</typeparam>
    /// <param name="call">The request</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>The answer</returns>
    public async Task<T> CallAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call(cancellationToken);
        }
        catch (Exception error)
        {
            HttpRequestException? httpError = error as HttpRequestException;
            if (httpError is not null && httpError.StatusCode == HttpStatusCode.Unauthorized)
                throw new ControlException(ControlErrorKind.Unavailable, "LMS refused the credentials", error);

            // A connection lost or timed out while Cometd is not connected is LMS out of reach
            bool notAnswered = (httpError is not null && httpError.StatusCode is null) || error is TaskCanceledException;
            if (notAnswered && !cancellationToken.IsCancellationRequested && this._state.Current.Value != ControlState.Connected)
                throw new ControlException(ControlErrorKind.Unavailable, "LMS cannot be reached", error);

            if (httpError is not null || error is IOException || error is InvalidDataException || error is JsonException
                || (error is TaskCanceledException && !cancellationToken.IsCancellationRequested))
                throw new ControlException(ControlErrorKind.Failed, $"LMS failed the request: {error.Message}", error);
            throw;
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// The JSON-RPC interface the requests go through
    /// </summary>
    public LmsRpcClient Rpc { get; }

    #endregion
}
