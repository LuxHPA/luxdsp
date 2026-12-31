// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using System.Net;
using System.Text.Json;

namespace LuxDsp.Control;

/// <summary>
/// Keeps a control connected to its music server: after each session that ends it opens the next one, after 1 second
/// the first time and 1 second more at each failure that follows, up to 10 seconds. The state of the connection is told
/// and logged when it changes, and a fault of the program is an error of the log. Where the credentials change only
/// with the settings, a session the server refuses them in is the last.
/// </summary>
public sealed partial class ServerConnection
{
    #region Static fields

    /// <summary>
    /// What the wait before a session grows by at each failure
    /// </summary>
    private static readonly TimeSpan s_backoffStep = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Longest wait before a session
    /// </summary>
    private static readonly TimeSpan s_maxBackoff = TimeSpan.FromSeconds(10);

    #endregion

    #region Fields

    /// <summary>
    /// The name of the music server in the log
    /// </summary>
    private readonly string _server;

    /// <summary>
    /// The log of the connection
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// Takes the state of the connection at each change
    /// </summary>
    private readonly Action<ControlState> _changed;

    /// <summary>
    /// Whether refused credentials end the connection
    /// </summary>
    private readonly bool _endsWhenRefused;

    /// <summary>
    /// Serializes the access to <see cref="_state"/> and <see cref="_connected"/>
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The last state told
    /// </summary>
    private ControlState? _state;

    /// <summary>
    /// Whether the current session connected
    /// </summary>
    private bool _connected;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the connection to <paramref name="server"/>, which opens with <see cref="RunAsync"/>
    /// </summary>
    /// <param name="server">The name of the music server in the log</param>
    /// <param name="logger">The log of the connection</param>
    /// <param name="changed">Takes the state of the connection at each change</param>
    /// <param name="endsWhenRefused">Whether refused credentials end the connection</param>
    public ServerConnection(
        string server, ILogger logger, Action<ControlState> changed, bool endsWhenRefused = false)
    {
        this._server = server;
        this._logger = logger;
        this._changed = changed;
        this._endsWhenRefused = endsWhenRefused;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Whether an error is of the connection or of what the server answered, rather than of the program. An item that is
    /// not there counts too, as a proxy answers so while its server restarts. The caller tells apart its own
    /// cancellation.
    /// </summary>
    /// <param name="error">The error</param>
    /// <returns>Whether the server failed</returns>
    public static bool IsFailure(Exception error) =>
        error is HttpRequestException || error is IOException || error is InvalidDataException || error is JsonException
        || error is TimeoutException || error is OperationCanceledException
        || error is ControlException { Kind: ControlErrorKind.NotFound };

    /// <summary>
    /// The current session connected: the wait after it begins again from the shortest
    /// </summary>
    public void Connected()
    {
        lock (this._gate)
        {
            this._connected = true;
        }
        this.Publish(ControlState.Connected, string.Empty);
    }

    /// <summary>
    /// Opens a session after the other until <paramref name="cancellationToken"/> is cancelled, or the server refuses
    /// credentials that end the connection. Call it once.
    /// </summary>
    /// <param name="session">
    /// Runs a session, which calls <see cref="Connected"/> once the server accepted it, until the connection ends
    /// </param>
    /// <param name="cancellationToken">Ends the connection</param>
    public async Task RunAsync(Func<CancellationToken, Task> session, CancellationToken cancellationToken)
    {
        TimeSpan backoff = TimeSpan.Zero;
        try
        {
            while (true)
            {
                try
                {
                    await session(cancellationToken);
                }
                catch (HttpRequestException refused) when (refused.StatusCode == HttpStatusCode.Unauthorized)
                {
                    this.Publish(ControlState.CredentialsRejected, refused.Message);
                    if (this._endsWhenRefused)
                        return;
                }
                catch (Exception error)
                {
                    if (!IsFailure(error))
                        LogSessionFaulted(this._logger, this._server, error);
                    cancellationToken.ThrowIfCancellationRequested();
                    this.Publish(ControlState.Unreachable, error.Message);
                }

                lock (this._gate)
                {
                    if (this._connected)
                    {
                        backoff = TimeSpan.Zero;
                        this._connected = false;
                    }
                }
                backoff = backoff + s_backoffStep < s_maxBackoff ? backoff + s_backoffStep : s_maxBackoff;
                await Task.Delay(backoff, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancellation ends the connection
            if (!cancellationToken.IsCancellationRequested)
                throw;
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Logs a change of the state of the connection
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="server">The name of the music server</param>
    /// <param name="state">The state</param>
    /// <param name="reason">Why the connection is not up; empty when it is</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "{Server} connection state={State} reason={Reason}")]
    private static partial void LogConnectionChanged(ILogger logger, string server, ControlState state, string reason);

    /// <summary>
    /// Logs a session that ended for a fault of the program
    /// </summary>
    /// <param name="logger">The log</param>
    /// <param name="server">The name of the music server</param>
    /// <param name="error">The fault</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "{Server} session faulted")]
    private static partial void LogSessionFaulted(ILogger logger, string server, Exception error);

    /// <summary>
    /// Tells and logs <paramref name="state"/> when it differs from the last state told
    /// </summary>
    /// <param name="state">The state of the connection</param>
    /// <param name="reason">Why the connection is not up; empty when it is</param>
    private void Publish(ControlState state, string reason)
    {
        lock (this._gate)
        {
            if (this._state == state)
                return;
            this._state = state;
        }

        LogConnectionChanged(this._logger, this._server, state, reason);
        this._changed(state);
    }

    #endregion
}
