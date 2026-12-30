// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources.Plex;
using LuxDsp.Sources.Plex.Tests;
using LuxDsp.Sources.Tests;
using LuxHPA.Api.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The routes of the Plex source, from the requests of a client to a server and a <c>plex.tv</c> of the test
/// </summary>
public sealed class PlexSourceApiTests : IAsyncLifetime
{
    #region Fields

    /// <summary>
    /// The database of the settings
    /// </summary>
    private readonly TemporaryDatabase _database = new TemporaryDatabase();

    /// <summary>
    /// The server of the account, with its <c>plex.tv</c>
    /// </summary>
    private FakePlex _plex = null!;

    /// <summary>
    /// The settings the routes save
    /// </summary>
    private SettingsStore _settings = null!;

    /// <summary>
    /// The web application with the routes
    /// </summary>
    private WebApplication _app = null!;

    /// <summary>
    /// The client of the routes
    /// </summary>
    private HttpClient _client = null!;

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the routes over new settings, and the account with its server
    /// </summary>
    public async Task InitializeAsync()
    {
        this._plex = await FakePlex.StartAsync("1");
        this._plex.Answers[FakePlex.StartPin] = _ => FakePlex.Pin(null);
        this._plex.Answers[FakePlex.ReadPin] = _ => FakePlex.Pin(FakePlex.AccountToken);
        this._plex.Answers[FakePlex.Resources] = _ => $"[{FakePlex.Device(FakePlex.Id, FakePlex.ServerToken)}]";
        this._settings = await this._database.LoadSettingsAsync();

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(this._settings);
        builder.Services.AddSingleton<SourceApis>();
        builder.Services.AddSingleton<ISourceApi>(new PlexSourceApi(
            [new PlexSourceProvider(NullLogger.Instance)],
            new PlexAccess(TemporaryDatabase.DeviceId, this._plex.PlexTvAddresses)));
        this._app = builder.Build();
        this._app.UseRouting();
        this._app.UseMiddleware<ApiErrorMiddleware>();
        this._app.Services.GetRequiredService<SourceApis>().Map(this._app.MapGroup("/api"));
        await this._app.StartAsync();
        this._client = new HttpClient { BaseAddress = new Uri($"{this._app.Urls.Single()}/api/settings/") };
    }

    /// <summary>
    /// Stops the routes and the servers and deletes the database
    /// </summary>
    public async Task DisposeAsync()
    {
        this._client.Dispose();
        await this._app.DisposeAsync();
        await this._plex.DisposeAsync();
        this._database.Dispose();
    }

    /// <summary>
    /// A login saves the source once the user approves its code, which ends it, and its token reads the libraries
    /// </summary>
    [Fact]
    public async Task TheApprovedCodeSavesTheSource()
    {
        this._plex.Answers[FakePlex.ReadPin] = _ => FakePlex.Pin(null);
        M.SourceUpdate.Plex source = SourceAt(this._plex.Address);
        M.LoginCode code = await this.StartAsync(source);
        Assert.Equal(new M.LoginCode("AB2D", "https://plex.tv/link/?pin=AB2D"), code);
        Assert.Null(await this.FinishAsync(code));

        this._plex.Answers[FakePlex.ReadPin] = _ => FakePlex.Pin(FakePlex.AccountToken);
        M.SourceSettings.Plex shown = Assert.IsType<M.SourceSettings.Plex>((await this.FinishAsync(code))!.Source);
        Assert.Equal(source.Address, shown.Address);
        Assert.Equal(source.Libraries, shown.Libraries);
        Assert.Equal(
            this._plex.Settings with
            {
                Server = this._plex.Settings.Server with { ClientId = TemporaryDatabase.DeviceId },
            },
            (await this._database.LoadSettingsAsync()).Current.Source);
        Assert.Equal(
            ["One", "Two"],
            (await this.PostAsync("plex-libraries", source, ApiJsonContext.Relaxed.ListMusicLibrary))
            .Select(library => library.Name));

        Assert.Equal("plex_code_expired", (await this.FailAsync("plex-code/login", code)).Code);
    }

    /// <summary>
    /// The user is given a code only for a server that answers
    /// </summary>
    [Fact]
    public async Task AnAddressWithoutAServerGivesNoCode()
    {
        M.ErrorBody refused = await this.FailAsync("plex-code", SourceAt(new Uri("http://127.0.0.1:1")));
        Assert.Equal("plex_unreachable", refused.Code);
        Assert.Empty(this._plex.Of(FakePlex.StartPin));
    }

    /// <summary>
    /// An account without the server saves nothing
    /// </summary>
    [Fact]
    public async Task AnAccountWithoutTheServerIsRefused()
    {
        this._plex.Answers[FakePlex.Resources] = _ => $"[{FakePlex.Device("x", FakePlex.ServerToken)}]";
        M.LoginCode code = await this.StartAsync(SourceAt(this._plex.Address));
        Assert.Equal("plex_server_not_in_account", (await this.FailAsync("plex-code/login", code)).Code);
        Assert.Null(this._settings.Current.Source);
    }

    /// <summary>
    /// A certificate this machine does not recognise is told with its fingerprint, and passes once it is accepted
    /// </summary>
    [Fact]
    public async Task AServerIsLoggedInToWithItsCertificateAccepted()
    {
        using X509Certificate2 certificate = CertificateCheck.CreateCertificate();
        await using LoopbackServer server = await LoopbackServer.StartAsync(
            context => context.Response.WriteAsync(FakePlex.Identity("1.43.6")), certificate);
        M.SourceUpdate.Plex source = SourceAt(server.Address);
        M.ErrorBody refused = await this.FailAsync("plex-code", source);
        string fingerprint = CertificateFingerprint.Of(certificate);
        Assert.Equal(("plex_certificate_refused", fingerprint), (refused.Code, refused.Params!["certificate"]));

        M.LoginCode code = await this.StartAsync(source with { AcceptedCertificate = fingerprint });
        M.RuntimeSettings? saved = await this.FinishAsync(code);
        Assert.Equal(fingerprint, ((M.SourceSettings.Plex)saved!.Source!).AcceptedCertificate);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A source with one of the libraries of the server
    /// </summary>
    /// <param name="address">The address</param>
    /// <returns>The source</returns>
    private static M.SourceUpdate.Plex SourceAt(Uri address) =>
        new M.SourceUpdate.Plex(address.OriginalString, null, [new M.MusicLibrary("1", "1")]);

    /// <summary>
    /// Starts a login
    /// </summary>
    /// <param name="source">The source it saves</param>
    /// <returns>The code</returns>
    private Task<M.LoginCode> StartAsync(M.SourceUpdate.Plex source) =>
        this.PostAsync("plex-code", source, ApiJsonContext.Relaxed.LoginCode);

    /// <summary>
    /// Asks what became of a login
    /// </summary>
    /// <param name="code">The code</param>
    /// <returns>The settings saved; <see langword="null"/> until the user approves the code</returns>
    private async Task<M.RuntimeSettings?> FinishAsync(M.LoginCode code) =>
        (await this.PostAsync("plex-code/login", code, ApiJsonContext.Relaxed.LoginOutcome)).Settings;

    /// <summary>
    /// Sends a request that is carried out
    /// </summary>
    /// <typeparam name="T">The answer</typeparam>
    /// <param name="path">The route among the settings</param>
    /// <param name="body">The body</param>
    /// <param name="type">The JSON of the answer</param>
    /// <returns>The answer</returns>
    private async Task<T> PostAsync<T>(string path, object body, JsonTypeInfo<T> type)
    {
        HttpResponseMessage response = await this.SendAsync(path, body);
        string text = await TextAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonSerializer.Deserialize(text, type)!;
    }

    /// <summary>
    /// Sends a request that is refused
    /// </summary>
    /// <param name="path">The route among the settings</param>
    /// <param name="body">The body</param>
    /// <returns>The failure</returns>
    private async Task<M.ErrorBody> FailAsync(string path, object body)
    {
        HttpResponseMessage response = await this.SendAsync(path, body);
        Assert.False(response.IsSuccessStatusCode);
        return JsonSerializer.Deserialize(await TextAsync(response), ApiJsonContext.Relaxed.ErrorEnvelope)!.Error;
    }

    /// <summary>
    /// Sends a request
    /// </summary>
    /// <param name="path">The route among the settings</param>
    /// <param name="body">The body</param>
    /// <returns>The answer</returns>
    private Task<HttpResponseMessage> SendAsync(string path, object body) =>
        this._client.PostAsync(
            path, JsonContent.Create(body, ApiJsonContext.Relaxed.Options.GetTypeInfo(body.GetType())));

    /// <summary>
    /// The text of an answer, which never holds a token
    /// </summary>
    /// <param name="response">The response</param>
    /// <returns>The text</returns>
    private static async Task<string> TextAsync(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(FakePlex.AccountToken, text);
        Assert.DoesNotContain(FakePlex.ServerToken, text);
        return text;
    }

    #endregion
}
