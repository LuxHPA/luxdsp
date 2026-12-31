// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources.Tests;
using LuxHPA.Api.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The routes of a source among the settings, with a client whose answers never hold a secret
/// </summary>
internal sealed class SourceRoutes : IAsyncDisposable
{
    #region Fields

    /// <summary>
    /// The web application with the routes
    /// </summary>
    private readonly WebApplication _app;

    /// <summary>
    /// The client of the routes
    /// </summary>
    private readonly HttpClient _client;

    /// <summary>
    /// What no answer holds
    /// </summary>
    private readonly IReadOnlyList<string> _secrets;

    #endregion

    #region Constructor

    /// <summary>
    /// Asks the routes of a web application that runs
    /// </summary>
    /// <param name="app">The web application</param>
    /// <param name="log">The log of the routes</param>
    /// <param name="secrets">What no answer holds</param>
    private SourceRoutes(WebApplication app, MemoryLogger<SettingsStore> log, IReadOnlyList<string> secrets)
    {
        this._app = app;
        this.Log = log;
        this._secrets = secrets;
        this._client = new HttpClient { BaseAddress = new Uri($"{app.Urls.Single()}/api/settings/") };
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the routes of a source
    /// </summary>
    /// <param name="settings">The settings the routes save</param>
    /// <param name="source">The source</param>
    /// <param name="secrets">What no answer holds</param>
    /// <returns>The routes</returns>
    public static async Task<SourceRoutes> StartAsync(
        SettingsStore settings, ISourceApi source, params IReadOnlyList<string> secrets)
    {
        MemoryLogger<SettingsStore> log = new MemoryLogger<SettingsStore>();
        WebApplication app = await LoopbackApi.StartAsync(
            services => services.AddSingleton<ILogger<SettingsStore>>(log).AddSingleton(settings)
                .AddSingleton<SourceApis>().AddSingleton(source),
            (api, services) => services.GetRequiredService<SourceApis>().Map(api));
        return new SourceRoutes(app, log, secrets);
    }

    /// <summary>
    /// Sends a request that is carried out
    /// </summary>
    /// <typeparam name="T">The answer</typeparam>
    /// <param name="path">The route among the settings</param>
    /// <param name="body">The body</param>
    /// <param name="type">The JSON of the answer</param>
    /// <returns>The answer</returns>
    public async Task<T> PostAsync<T>(string path, object body, JsonTypeInfo<T> type)
    {
        HttpResponseMessage response = await this.SendAsync(path, body);
        string text = await this.TextAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonSerializer.Deserialize(text, type)!;
    }

    /// <summary>
    /// Sends a request that is refused
    /// </summary>
    /// <param name="path">The route among the settings</param>
    /// <param name="body">The body</param>
    /// <returns>The failure</returns>
    public async Task<M.ErrorBody> FailAsync(string path, object body)
    {
        HttpResponseMessage response = await this.SendAsync(path, body);
        Assert.False(response.IsSuccessStatusCode);
        return JsonSerializer.Deserialize(
            await this.TextAsync(response), ApiJsonContext.Relaxed.ErrorEnvelope)!.Error;
    }

    /// <summary>
    /// Asks what became of a login with a code until it ended
    /// </summary>
    /// <param name="kind">The kind of the source</param>
    /// <param name="code">The code</param>
    /// <returns>The settings saved, the servers of the account or the failure</returns>
    public async Task<(M.RuntimeSettings? Saved, IReadOnlyList<M.FoundServer>? Servers, M.ErrorBody? Failure)>
        EndLoginAsync(string kind, M.LoginCode code)
    {
        using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            using HttpResponseMessage response = await this.SendAsync($"{kind}-code/login", code);
            string text = await this.TextAsync(response);
            if (!response.IsSuccessStatusCode)
                return (null, null, JsonSerializer.Deserialize(text, ApiJsonContext.Relaxed.ErrorEnvelope)!.Error);
            M.LoginOutcome outcome = JsonSerializer.Deserialize(text, ApiJsonContext.Relaxed.LoginOutcome)!;
            if (outcome.Settings is not null || outcome.Servers is not null)
                return (outcome.Settings, outcome.Servers, null);

            await Task.Delay(5, limit.Token);
        }
    }

    /// <summary>
    /// Sends a request
    /// </summary>
    /// <param name="path">The route among the settings</param>
    /// <param name="body">The body</param>
    /// <returns>The answer</returns>
    public Task<HttpResponseMessage> SendAsync(string path, object body) =>
        this._client.PostAsync(
            path, JsonContent.Create(body, ApiJsonContext.Relaxed.Options.GetTypeInfo(body.GetType())));

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        this._client.Dispose();
        await this._app.DisposeAsync();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The text of an answer
    /// </summary>
    /// <param name="response">The response</param>
    /// <returns>The text</returns>
    private async Task<string> TextAsync(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync();
        Assert.All(this._secrets, secret => Assert.DoesNotContain(secret, text));
        return text;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The log of the routes
    /// </summary>
    public MemoryLogger<SettingsStore> Log { get; }

    #endregion
}
