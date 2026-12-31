// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources.Jellyfin;
using LuxHPA.Api.Json;
using Microsoft.Extensions.Logging.Abstractions;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The routes of the Jellyfin source, from the requests of a client to a server of the test
/// </summary>
public sealed class JellyfinSourceApiTests : IAsyncLifetime
{
    #region Constants

    /// <summary>
    /// The question whether the user approved a code
    /// </summary>
    private const string Asked = "GET QuickConnect/Connect";

    #endregion

    #region Fields

    /// <summary>
    /// The database of the settings
    /// </summary>
    private readonly TemporaryDatabase _database = new TemporaryDatabase();

    /// <summary>
    /// The server
    /// </summary>
    private FakeJellyfin _server = null!;

    /// <summary>
    /// The settings the routes save
    /// </summary>
    private SettingsStore _settings = null!;

    /// <summary>
    /// The routes
    /// </summary>
    private SourceRoutes _routes = null!;

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the routes over new settings, and the server, whose user has not approved any code
    /// </summary>
    public async Task InitializeAsync()
    {
        this._server = await FakeJellyfin.StartAsync();
        this._server.Answers["POST QuickConnect/Initiate"] = _ =>
        {
            int number = this._server.Of("POST QuickConnect/Initiate").Count;
            return $$"""{"Secret":"secret{{number}}","Code":"{{number}}","Authenticated":false}""";
        };
        this._server.Answers[Asked] = _ => """{"Secret":"","Code":"","Authenticated":false}""";
        this._server.Answers["POST Users/AuthenticateWithQuickConnect"] = _ =>
            $$"""{"User":{"Id":"user","Name":"User"},"AccessToken":"{{FakeJellyfin.Token}}"}""";
        this._settings = await this._database.LoadSettingsAsync();
        this._routes = await SourceRoutes.StartAsync(
            this._settings,
            new JellyfinSourceApi([new JellyfinSourceProvider(NullLogger.Instance)], "lux"),
            FakeJellyfin.Token,
            "secret");
    }

    /// <summary>
    /// Stops the routes and the server and deletes the database
    /// </summary>
    public async Task DisposeAsync()
    {
        await this._routes.DisposeAsync();
        await this._server.DisposeAsync();
        this._database.Dispose();
    }

    /// <summary>
    /// The server revokes the token in use when the user approves a code: the login is saved also when no page asks
    /// for it any more, and a page that asks later is told so
    /// </summary>
    [Fact]
    public async Task ACodeApprovedWithNobodyAskingSavesTheSource()
    {
        M.LoginCode code = await this.StartAsync();
        await FakeJellyfin.UntilAsync(() => this._server.Of(Asked).Count > 0);
        this._server.Answers[Asked] = _ => """{"Secret":"","Code":"","Authenticated":true}""";
        await FakeJellyfin.UntilAsync(() => this._settings.Current.Source is not null);
        Assert.Equal(this._server.Settings, this._settings.Current.Source);
        Assert.NotNull((await this._routes.EndLoginAsync("jellyfin", code)).Saved);
    }

    /// <summary>
    /// A server that fails while the user approves the code, or as it gives the login, is asked again: the token in use
    /// is already revoked
    /// </summary>
    [Fact]
    public async Task AServerThatFailsDuringALoginIsAskedAgain()
    {
        const string Finished = "POST Users/AuthenticateWithQuickConnect";
        this._server.Refusal = request => request.Path == Asked ? 503 : null;
        M.LoginCode code = await this.StartAsync();
        await FakeJellyfin.UntilAsync(() => this._server.Of(Asked).Count > 0);
        this._server.Answers[Asked] = _ => """{"Secret":"","Code":"","Authenticated":true}""";
        this._server.Refusal = request => request.Path == Finished ? 503 : null;
        await FakeJellyfin.UntilAsync(() => this._server.Of(Finished).Count > 0);
        this._server.Refusal = _ => null;
        Assert.NotNull((await this._routes.EndLoginAsync("jellyfin", code)).Saved);
        Assert.Equal(this._server.Settings, this._settings.Current.Source);
    }

    /// <summary>
    /// A server proposed to the user shows in the settings without a source; the one whose login is stored is not
    /// proposed, however its address ends
    /// </summary>
    [Fact]
    public async Task AServerIsProposedUntilItsLoginIsStored()
    {
        M.ProposedSource server = new M.ProposedSource("jellyfin", this.Source.Address);
        M.RuntimeSettings proposed = await this._routes.PostAsync(
            "jellyfin-proposal", server, ApiJsonContext.Relaxed.RuntimeSettings);
        Assert.Null(proposed.Source);
        Assert.Equal(server, proposed.Proposed);
        await this._routes.FailAsync("jellyfin-proposal", server with { Address = "ftp://127.0.0.1" });

        await this._settings.UpdateAsync(current => current with { Source = this._server.Settings });
        M.RuntimeSettings entered = await this._routes.PostAsync(
            "jellyfin-proposal",
            server with { Address = $"{server.Address.TrimEnd('/')}/" },
            ApiJsonContext.Relaxed.RuntimeSettings);
        Assert.Null(entered.Proposed);
        Assert.Equal(this._server.Settings, this._settings.Current.Source);
    }

    /// <summary>
    /// A code the server forgot ends the login, and the reason goes in the log also when no page asks for it
    /// </summary>
    [Fact]
    public async Task AnExpiredCodeEndsTheLogin()
    {
        this._server.Refusal = request => request.Path == Asked ? 404 : null;
        M.LoginCode code = await this.StartAsync();
        await FakeJellyfin.UntilAsync(() => this._routes.Log.Lines.Any(
            line => line.Contains("login failed kind=jellyfin error=jellyfin_code_expired")));
        Assert.Equal("jellyfin_code_expired", (await this._routes.EndLoginAsync("jellyfin", code)).Failure!.Code);
        Assert.Single(this._server.Of(Asked));
    }

    /// <summary>
    /// A login with the password saves the source, and a password refused is told as such and saves nothing
    /// </summary>
    [Fact]
    public async Task ThePasswordSavesTheSource()
    {
        const string LogIn = "POST Users/AuthenticateByName";
        M.JellyfinPasswordLogin login = new M.JellyfinPasswordLogin(
            this.Source, new M.CredentialsUpdate("User", "secret"));
        this._server.Refusal = request => request.Path == LogIn ? 401 : null;
        Assert.Equal("jellyfin_credentials_refused", (await this._routes.FailAsync("jellyfin-login", login)).Code);
        Assert.Null(this._settings.Current.Source);

        this._server.Refusal = _ => null;
        this._server.Answers[LogIn] = _ =>
            $$"""{"User":{"Id":"user","Name":"User"},"AccessToken":"{{FakeJellyfin.Token}}"}""";
        M.RuntimeSettings saved = await this._routes.PostAsync(
            "jellyfin-login", login, ApiJsonContext.Relaxed.RuntimeSettings);
        Assert.Equal("User", Assert.IsType<M.SourceSettings.Jellyfin>(saved.Source).Username);
        Assert.Equal(this._server.Settings, this._settings.Current.Source);
        Assert.Equal("""{"Username":"User","Pw":"secret"}""", this._server.Of(LogIn)[^1].Body);
    }

    /// <summary>
    /// A newer code and the user who cancels both end a wait: a code approved after them saves nothing
    /// </summary>
    [Fact]
    public async Task ANewerCodeAndACancelEndTheWait()
    {
        await this.StartAsync();
        M.LoginCode newer = await this.StartAsync();
        await FakeJellyfin.UntilAsync(() => this._server.Of(Asked).Count == 2);
        (await this._routes.SendAsync("jellyfin-code/cancel", newer)).EnsureSuccessStatusCode();
        this._server.Answers[Asked] = _ => """{"Secret":"","Code":"","Authenticated":true}""";
        Assert.Equal("jellyfin_code_expired", (await this._routes.EndLoginAsync("jellyfin", newer)).Failure!.Code);
        // Longer than the time between two questions
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        Assert.Equal(2, this._server.Of(Asked).Count);
        Assert.Null(this._settings.Current.Source);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Starts a login with a code
    /// </summary>
    /// <returns>The code</returns>
    private Task<M.LoginCode> StartAsync() =>
        this._routes.PostAsync("jellyfin-code", this.Source, ApiJsonContext.Relaxed.LoginCode);

    #endregion

    #region Properties

    /// <summary>
    /// The source to log in to
    /// </summary>
    private M.SourceUpdate.Jellyfin Source =>
        new M.SourceUpdate.Jellyfin(this._server.Settings.Server.Address.OriginalString, null, []);

    #endregion
}
