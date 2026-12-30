// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Common;
using System.Diagnostics;
using System.Net;
using System.Security.Authentication;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// The wait for a server that is away, as one that restarts: a file is asked for again until the server has been away
/// for <see cref="Patience"/>
/// </summary>
internal sealed class ServerWait
{
    #region Static fields

    /// <summary>
    /// The longest a server is waited for
    /// </summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    #endregion

    #region Fields

    /// <summary>
    /// The waits between the requests tried
    /// </summary>
    private readonly ExponentialBackoff _backoff =
        new ExponentialBackoff(TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(4));

    /// <summary>
    /// When the first request without an answer began; <see langword="null"/> while the server sends
    /// </summary>
    private long? _began;

    #endregion

    #region Public methods

    /// <summary>
    /// Opens a file, trying again while the server is away. A refusal of the server is not tried again.
    /// </summary>
    /// <typeparam name="T">The file</typeparam>
    /// <param name="open">Opens it</param>
    /// <param name="cancellationToken">Abandons the opening</param>
    /// <returns>The file</returns>
    public async Task<T> OpenAsync<T>(Func<CancellationToken, Task<T>> open, CancellationToken cancellationToken)
    {
        while (true)
        {
            if (this._began is null)
                this._began = Stopwatch.GetTimestamp();
            else
                await this._backoff.WaitAsync(cancellationToken);

            try
            {
                return await open(cancellationToken);
            }
            catch (Exception error)
            {
                if (!IsAway(error) || cancellationToken.IsCancellationRequested || this.IsOver)
                    throw;
            }
        }
    }

    /// <summary>
    /// The server sends: the next wait begins anew
    /// </summary>
    public void Reset()
    {
        this._began = null;
        this._backoff.Reset();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Whether a request failed because the server is away: nobody answers, or only the proxy in front of it does
    /// </summary>
    /// <param name="error">The failure</param>
    /// <returns>Whether the server is away</returns>
    private static bool IsAway(Exception error) => error switch
    {
        // The server is there, and its certificate or its protocol is refused
        HttpRequestException when error.GetBaseException() is AuthenticationException => false,
        HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError } => true,
        OperationCanceledException => true,
        _ => false,
    };

    #endregion

    #region Properties

    /// <summary>
    /// Whether the server has been away for longer than it is waited for
    /// </summary>
    public bool IsOver => this._began is long began && Stopwatch.GetElapsedTime(began) > Patience;

    #endregion
}
