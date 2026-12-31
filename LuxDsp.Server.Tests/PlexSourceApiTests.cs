// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources.Plex;
using LuxDsp.Sources.Plex.Tests;
using LuxDsp.Sources.Tests;
using LuxHPA.Api.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Cryptography.X509Certificates;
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
    /// The routes
    /// </summary>
    private SourceRoutes _routes = null!;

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
        this._routes = await SourceRoutes.StartAsync(
            this._settings,
            new PlexSourceApi(
                [new PlexSourceProvider(NullLogger.Instance)],
                new PlexAccess(TemporaryDatabase.DeviceId, this._plex.PlexTvAddresses)),
            FakePlex.AccountToken,
            FakePlex.ServerToken);
    }

    /// <summary>
    /// Stops the routes and the servers and deletes the database
    /// </summary>
    public async Task DisposeAsync()
    {
        await this._routes.DisposeAsync();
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
        Assert.Null((await this._routes.PostAsync(
            "plex-code/login", code, ApiJsonContext.Relaxed.LoginOutcome)).Settings);

        this._plex.Answers[FakePlex.ReadPin] = _ => FakePlex.Pin(FakePlex.AccountToken);
        M.SourceSettings.Plex shown = Assert.IsType<M.SourceSettings.Plex>(
            (await this._routes.EndLoginAsync("plex", code)).Saved!.Source);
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
            (await this._routes.PostAsync("plex-libraries", source, ApiJsonContext.Relaxed.ListMusicLibrary))
            .Select(library => library.Name));

        Assert.Equal("plex_code_expired", (await this._routes.FailAsync("plex-code/login", code)).Code);
    }

    /// <summary>
    /// A login without an address gives the servers of the account, and the one chosen is saved: a choice that fails
    /// can be followed by another, and the one saved ends the login
    /// </summary>
    [Fact]
    public async Task AServerOfTheAccountIsChosen()
    {
        this._plex.Answers[FakePlex.Resources] = _ =>
            $"[{FakePlex.Device(FakePlex.Id, FakePlex.ServerToken, "Home", "server", this._plex.Address)}]";
        M.SourceUpdate.Plex source = SourceAt(this._plex.Address);
        M.LoginCode code = await this.StartAsync(source with { Address = "" });
        Assert.Equal(
            [new M.FoundServer("Home", source.Address)], (await this._routes.EndLoginAsync("plex", code)).Servers!);
        Assert.Null(this._settings.Current.Source);

        M.SourceUpdate.Plex away = SourceAt(new Uri("http://127.0.0.1:1"));
        Assert.Equal(
            "plex_unreachable",
            (await this._routes.FailAsync("plex-login", new M.PlexServerLogin(away, code))).Code);
        M.PlexServerLogin choice = new M.PlexServerLogin(source, code);
        Assert.Equal(
            source.Address,
            ((M.SourceSettings.Plex)(await this._routes.PostAsync(
                "plex-login", choice, ApiJsonContext.Relaxed.RuntimeSettings)).Source!).Address);
        Assert.Equal(this._plex.Settings.Login, ((PlexSourceSettings)this._settings.Current.Source!).Login);
        Assert.Equal("plex_code_expired", (await this._routes.FailAsync("plex-login", choice)).Code);
    }

    /// <summary>
    /// The user is given a code only for a server that answers
    /// </summary>
    [Fact]
    public async Task AnAddressWithoutAServerGivesNoCode()
    {
        M.ErrorBody refused = await this._routes.FailAsync("plex-code", SourceAt(new Uri("http://127.0.0.1:1")));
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
        Assert.Equal("plex_server_not_in_account", (await this._routes.EndLoginAsync("plex", code)).Failure!.Code);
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
        M.ErrorBody refused = await this._routes.FailAsync("plex-code", source);
        string fingerprint = CertificateFingerprint.Of(certificate);
        Assert.Equal(("plex_certificate_refused", fingerprint), (refused.Code, refused.Params!["certificate"]));

        M.LoginCode code = await this.StartAsync(source with { AcceptedCertificate = fingerprint });
        M.RuntimeSettings? saved = (await this._routes.EndLoginAsync("plex", code)).Saved;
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
        this._routes.PostAsync("plex-code", source, ApiJsonContext.Relaxed.LoginCode);

    #endregion
}
