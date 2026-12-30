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
        this.List(FakePlex.Device(FakePlex.Id, FakePlex.Name, FakePlex.ServerToken, At(this._plex.Address)));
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
    /// A login gives the servers of the account once the user approves it, and the choice of one saves the source with
    /// its tokens, which end the login
    /// </summary>
    [Fact]
    public async Task TheChoiceAfterALoginSavesTheSource()
    {
        this._plex.Answers[FakePlex.StartPin] = _ => FakePlex.Pin(null);
        this._plex.Answers[FakePlex.ReadPin] = _ => FakePlex.Pin(null);
        M.PlexPin pin = await this.PostAsync("plex-login", null, ApiJsonContext.Relaxed.PlexPin);
        Assert.Equal(new M.PlexPin("AB2D", "https://plex.tv/link/?pin=AB2D"), pin);
        Assert.Null((await this.ServersAsync(pin)).Servers);

        this._plex.Answers[FakePlex.ReadPin] = _ => FakePlex.Pin(FakePlex.AccountToken);
        M.PlexServer server = Assert.Single((await this.ServersAsync(pin)).Servers!);
        Assert.Equal(new M.PlexServer(FakePlex.Id, FakePlex.Name), server);

        M.PlexServerChoice choice = new M.PlexServerChoice(server.Id, null, pin.Code);
        M.RuntimeSettings saved = await this.ChooseAsync(choice);
        M.SourceSettings.Plex shown = Assert.IsType<M.SourceSettings.Plex>(saved.Source);
        Assert.Equal((server, this._plex.Address.OriginalString), (shown.Server, shown.Address));
        Assert.Empty(shown.Libraries);
        Assert.Equal(
            this._plex.Settings with
            {
                Server = this._plex.Settings.Server with { ClientId = TemporaryDatabase.DeviceId },
                MusicFolders = [],
            },
            (await this._database.LoadSettingsAsync()).Current.Source);

        Assert.Equal("plex_pin_expired", (await this.FailAsync("plex-server", choice)).Code);
    }

    /// <summary>
    /// The account of the saved source lists its servers and gives another one without a login: the libraries chosen
    /// stay with their server
    /// </summary>
    [Fact]
    public async Task TheStoredLoginChangesServer()
    {
        await using FakePlex other = await FakePlex.StartAsync();
        other.Answers["GET identity"] = _ => FakePlex.Identity("1.43.6", "x");
        this.List(
            FakePlex.Device(FakePlex.Id, FakePlex.Name, FakePlex.ServerToken, At(this._plex.Address)),
            FakePlex.Device("x", "Cabin", FakePlex.ServerToken, At(other.Address)));
        Assert.Equal(
            "plex_login_required", (await this.FailAsync("plex-server", new M.PlexServerChoice("x", null))).Code);

        await this.StoreAsync();
        Assert.Equal(
            [new M.PlexServer("x", "Cabin"), new M.PlexServer(FakePlex.Id, FakePlex.Name)],
            await this.ReadAsync(
                await this._client.GetAsync("plex-servers"), ApiJsonContext.Relaxed.ListPlexServer));
        Assert.Equal(
            ["One", "Two"],
            (await this.PostAsync(
                "plex-libraries",
                new M.SourceUpdate.Plex(null, []),
                ApiJsonContext.Relaxed.ListMusicLibrary)).Select(library => library.Name));

        M.RuntimeSettings same = await this.ChooseAsync(new M.PlexServerChoice(FakePlex.Id, null));
        Assert.Equal("1", Assert.Single(((M.SourceSettings.Plex)same.Source!).Libraries).Id);
        M.SourceSettings.Plex moved =
            (M.SourceSettings.Plex)(await this.ChooseAsync(new M.PlexServerChoice("x", null))).Source!;
        Assert.Equal((new M.PlexServer("x", "Cabin"), 0), (moved.Server, moved.Libraries.Count));

        M.ErrorBody gone = await this.FailAsync("plex-server", new M.PlexServerChoice("y", null));
        Assert.Equal(("not_found", "plex_server"), (gone.Code, gone.Params!["resource"]));
    }

    /// <summary>
    /// A certificate this machine does not recognise is told with its fingerprint, and passes once it is accepted
    /// </summary>
    [Fact]
    public async Task AServerIsChosenWithItsCertificateAccepted()
    {
        using X509Certificate2 certificate = CertificateCheck.CreateCertificate();
        await using LoopbackServer server = await LoopbackServer.StartAsync(
            context => context.Response.WriteAsync(FakePlex.Identity("1.43.6")), certificate);
        this.List(FakePlex.Device(FakePlex.Id, FakePlex.Name, FakePlex.ServerToken, At(server.Address)));
        await this.StoreAsync();

        M.PlexServerChoice choice = new M.PlexServerChoice(FakePlex.Id, null);
        M.ErrorBody refused = await this.FailAsync("plex-server", choice);
        string fingerprint = CertificateFingerprint.Of(certificate);
        Assert.Equal(("plex_certificate_refused", fingerprint), (refused.Code, refused.Params!["certificate"]));

        M.RuntimeSettings saved = await this.ChooseAsync(choice with { AcceptedCertificate = fingerprint });
        Assert.Equal(fingerprint, ((M.SourceSettings.Plex)saved.Source!).AcceptedCertificate);
    }

    /// <summary>
    /// An account that no longer takes its token is told apart from a server that does not
    /// </summary>
    [Fact]
    public async Task ARefusedAccountNeedsALogin()
    {
        await this.StoreAsync();
        this._plex.Refusal = request => request.Path == FakePlex.Resources ? 401 : null;
        M.ErrorBody refused = await this.FailAsync("plex-server", new M.PlexServerChoice(FakePlex.Id, null));
        Assert.Equal("plex_tv_credentials_refused", refused.Code);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The JSON of an address in the network of a server
    /// </summary>
    /// <param name="address">The address</param>
    /// <returns>The address</returns>
    private static string At(Uri address) => FakePlex.Connection(address.OriginalString, local: true);

    /// <summary>
    /// Sets the devices of the account
    /// </summary>
    /// <param name="devices">The JSON of the devices</param>
    private void List(params string[] devices) =>
        this._plex.Answers[FakePlex.Resources] = _ => $"[{string.Join(',', devices)}]";

    /// <summary>
    /// Stores the source of the server, with one of its libraries
    /// </summary>
    private Task StoreAsync() =>
        this._settings.UpdateAsync(current => current with { Source = this._plex.Settings });

    /// <summary>
    /// Asks what became of a login
    /// </summary>
    /// <param name="pin">The login</param>
    /// <returns>The answer</returns>
    private Task<M.PlexLogin> ServersAsync(M.PlexPin pin) =>
        this.PostAsync("plex-login/servers", pin, ApiJsonContext.Relaxed.PlexLogin);

    /// <summary>
    /// Chooses a server
    /// </summary>
    /// <param name="choice">The choice</param>
    /// <returns>The settings saved</returns>
    private Task<M.RuntimeSettings> ChooseAsync(M.PlexServerChoice choice) =>
        this.PostAsync("plex-server", choice, ApiJsonContext.Relaxed.RuntimeSettings);

    /// <summary>
    /// Sends a request that is carried out
    /// </summary>
    /// <typeparam name="T">The answer</typeparam>
    /// <param name="path">The route among the settings</param>
    /// <param name="body">The body; <see langword="null"/> for none</param>
    /// <param name="type">The JSON of the answer</param>
    /// <returns>The answer</returns>
    private async Task<T> PostAsync<T>(string path, object? body, JsonTypeInfo<T> type) =>
        await this.ReadAsync(await this.SendAsync(path, body), type);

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
    /// <param name="body">The body; <see langword="null"/> for none</param>
    /// <returns>The answer</returns>
    private Task<HttpResponseMessage> SendAsync(string path, object? body) =>
        this._client.PostAsync(
            path,
            body is null
                ? null
                : JsonContent.Create(body, ApiJsonContext.Relaxed.Options.GetTypeInfo(body.GetType())));

    /// <summary>
    /// Reads the answer of a request that was carried out
    /// </summary>
    /// <typeparam name="T">The answer</typeparam>
    /// <param name="response">The response</param>
    /// <param name="type">The JSON of the answer</param>
    /// <returns>The answer</returns>
    private async Task<T> ReadAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> type)
    {
        string text = await TextAsync(response);
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonSerializer.Deserialize(text, type)!;
    }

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
