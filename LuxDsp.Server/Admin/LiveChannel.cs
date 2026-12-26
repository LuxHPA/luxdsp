// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Ui.Services;
using LuxHPA.Api.Json;
using LuxHPA.Api.Live;

namespace LuxDsp.Server.Admin;

/// <summary>
/// The live hub of this server, reached at the address of the API with the session of the circuit. It keeps no log: the
/// log of this server would tell the connections of its own pages
/// </summary>
public sealed class LiveChannel : LiveConnection, ILiveChannel, IAsyncDisposable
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

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the channel of a circuit
    /// </summary>
    /// <param name="api">The client of the API of this server</param>
    /// <param name="session">The session of the circuit</param>
    public LiveChannel(HttpClient api, CircuitSession session)
        : base(ApiJsonContext.Relaxed.Options, NullLogger.Instance)
    {
        this._api = api;
        this._session = session;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public async ValueTask DisposeAsync() => await this.StopAsync();

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async ValueTask<Action<HttpConnectionOptions>> AccessAsync()
    {
        Dictionary<string, string> headers = await this._session.HeadersAsync();
        return options =>
        {
            foreach (KeyValuePair<string, string> header in headers)
                options.Headers[header.Key] = header.Value;
        };
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    protected override Uri? Address => this._api.BaseAddress;

    #endregion
}
