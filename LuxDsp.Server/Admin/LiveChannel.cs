// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.SignalR.Client;
using LuxDsp.Ui.Services;
using LuxHPA.Api;
using LuxHPA.Api.Client;
using LuxHPA.Api.Json;

namespace LuxDsp.Server.Admin;

/// <summary>
/// The live hub of this server, reached at the address of the API with the session of the circuit. Each start opens
/// its own connection, which reconnects by itself; when the server closes it in another way, a new one starts with the
/// same delays. The events of a connection count only while it is the current one, so that the close of a stopped
/// connection reaches nobody
/// </summary>
public sealed class LiveChannel : ILiveChannel, IAsyncDisposable
{
    #region Fields

    /// <summary>
    /// The client of the API of this server, whose address the hub is reached at
    /// </summary>
    private readonly HttpClient _api;

    /// <summary>
    /// The session of the circuit
    /// </summary>
    private readonly CircuitSession _session;

    /// <summary>
    /// The current connection, whose events count
    /// </summary>
    private HubConnection? _connection;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the channel of a circuit
    /// </summary>
    /// <param name="api">The client of the API of this server</param>
    /// <param name="session">The session of the circuit</param>
    public LiveChannel(HttpClient api, CircuitSession session)
    {
        this._api = api;
        this._session = session;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        Dictionary<string, string> headers = await this._session.HeadersAsync();
        HubConnection started = new HubConnectionBuilder()
            .WithUrl(new Uri(this._api.BaseAddress!, "hubs/live"), options =>
            {
                foreach (KeyValuePair<string, string> header in headers)
                    options.Headers[header.Key] = header.Value;
            })
            .AddJsonProtocol(json => json.PayloadSerializerOptions = ApiJsonContext.Relaxed.Options)
            .WithAutomaticReconnect(new LiveRetryPolicy())
            .Build();
        started.On<ControlSnapshot, ulong>("Changed", (snapshot, revision) =>
        {
            Func<ControlSnapshot, ulong, Task>? changed = this.Changed;
            if (this._connection != started || changed is null)
                return Task.CompletedTask;
            return changed(snapshot, revision);
        });
        started.Reconnecting += _ =>
        {
            Func<Task>? interrupted = this.Interrupted;
            if (this._connection != started || interrupted is null)
                return Task.CompletedTask;
            return interrupted();
        };
        started.Reconnected += _ =>
        {
            Func<Task>? opened = this.Opened;
            if (this._connection != started || opened is null)
                return Task.CompletedTask;
            return opened();
        };
        started.Closed += async error =>
        {
            if (this._connection != started)
                return;
            if (LiveRetry.IsRefusal(error))
            {
                await (this.Refused?.Invoke() ?? Task.CompletedTask);
            }
            else if (!cancellationToken.IsCancellationRequested)
            {
                await (this.Interrupted?.Invoke() ?? Task.CompletedTask);
                _ = this.StartAsync(cancellationToken);
            }
        };
        HubConnection? previous = this._connection;
        this._connection = started;
        if (previous is not null)
            await previous.DisposeAsync();

        for (long attempts = 0; ; attempts++)
        {
            if (this._connection != started)
                return;
            try
            {
                await started.StartAsync(cancellationToken);
                break;
            }
            catch (Exception error)
            {
                if (LiveRetry.IsRefusal(error))
                {
                    if (this._connection == started)
                        await (this.Refused?.Invoke() ?? Task.CompletedTask);
                    return;
                }
                if (cancellationToken.IsCancellationRequested)
                    throw;
                await Task.Delay(LiveRetry.Delay(attempts), cancellationToken);
            }
        }
        if (this._connection == started)
            await (this.Opened?.Invoke() ?? Task.CompletedTask);
    }

    /// <inheritdoc/>
    public async Task StopAsync()
    {
        HubConnection? stopped = this._connection;
        this._connection = null;
        if (stopped is not null)
            await stopped.DisposeAsync();
    }

    /// <inheritdoc/>
    public Task<LiveSnapshot> GetSnapshotAsync(CancellationToken cancellationToken) =>
        (this._connection ?? throw new InvalidOperationException("The live channel is not started"))
            .InvokeAsync<LiveSnapshot>("Snapshot", cancellationToken);

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => this._connection?.DisposeAsync() ?? ValueTask.CompletedTask;

    #endregion

    #region Events

    /// <inheritdoc/>
    public event Func<Task>? Opened;

    /// <inheritdoc/>
    public event Func<Task>? Interrupted;

    /// <inheritdoc/>
    public event Func<Task>? Refused;

    /// <inheritdoc/>
    public event Func<ControlSnapshot, ulong, Task>? Changed;

    #endregion
}
