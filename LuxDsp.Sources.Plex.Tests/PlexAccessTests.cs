// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Tests;
using Microsoft.AspNetCore.Http;
using System.Security.Cryptography.X509Certificates;

namespace LuxDsp.Sources.Plex.Tests;

/// <summary>
/// The search of the servers and the login through <c>plex.tv</c>
/// </summary>
public sealed class PlexAccessTests
{
    #region Public methods

    /// <summary>
    /// A certificate that this machine does not recognise passes only when it is the one the user accepted
    /// </summary>
    [Fact]
    public Task OnlyTheAcceptedCertificatePasses() => CertificateCheck.RunAsync(
        PlexSourceProvider.SourceKind,
        FakePlex.Identity("1.43.6"),
        (address, accepted) => new PlexAccess("lux").GetServerAsync(address, accepted, CancellationToken.None));

    /// <summary>
    /// A PIN is waited for until the user approves it, and an expired one is told apart
    /// </summary>
    [Fact]
    public async Task ThePinGivesTheTokenOnceApproved()
    {
        await using FakePlex server = await FakePlex.StartAsync();
        PlexAccess access = new PlexAccess("lux", server.PlexTvAddresses);
        server.Answers[FakePlex.StartPin] = _ => FakePlex.Pin(null);
        PlexPin pin = await access.StartPinAsync(CancellationToken.None);
        Assert.Equal("AB2D", pin.Code);

        server.Answers[FakePlex.ReadPin] = _ => FakePlex.Pin(null);
        Assert.Null(await access.FinishPinAsync(pin.Id, CancellationToken.None));
        server.Answers[FakePlex.ReadPin] = _ => FakePlex.Pin("given");
        Assert.Equal("given", await access.FinishPinAsync(pin.Id, CancellationToken.None));
        Assert.All(
            server.Requests.Where(request => request.Path.Contains("pins")),
            request => Assert.Equal("lux", request.Headers["X-Plex-Client-Identifier"]));

        server.Refusal = _ => 404;
        ControlException error = await Assert.ThrowsAsync<ControlException>(
            () => access.FinishPinAsync(pin.Id, CancellationToken.None));
        Assert.Equal("plex_code_expired", error.Message);
    }

    /// <summary>
    /// The account gives its token for the server at the address, and an account without that server is told apart
    /// </summary>
    [Fact]
    public async Task TheAccountGivesTheTokenOfTheServer()
    {
        await using FakePlex server = await FakePlex.StartAsync();
        PlexAccess access = new PlexAccess("lux", server.PlexTvAddresses);
        PlexServer found = await access.GetServerAsync(server.Address, null, CancellationToken.None);
        Assert.Equal(server.Settings.Server, found);

        string other = FakePlex.Device("x", "other");
        server.Answers[FakePlex.Resources] = _ => $"[{other},{FakePlex.Device(FakePlex.Id, FakePlex.ServerToken)}]";
        PlexLogin login = await access.LogInAsync(found, FakePlex.AccountToken, CancellationToken.None);
        Assert.Equal(server.Settings.Login, login);
        Assert.Equal(
            ["One", "Two"],
            (await access.ReadMusicFoldersAsync(found, login, CancellationToken.None)).Select(folder => folder.Name));

        server.Answers[FakePlex.Resources] = _ => $"[{other}]";
        ControlException error = await Assert.ThrowsAsync<ControlException>(
            () => access.LogInAsync(found, FakePlex.AccountToken, CancellationToken.None));
        Assert.Equal("plex_server_not_in_account", error.Message);
    }

    /// <summary>
    /// A server too old is told apart from one that is not there
    /// </summary>
    [Fact]
    public async Task AnOldServerIsRefused()
    {
        await using FakePlex server = await FakePlex.StartAsync();
        server.Answers["GET identity"] = _ => FakePlex.Identity("1.40.0.1-abc");
        ControlException error = await Assert.ThrowsAsync<ControlException>(
            () => new PlexAccess("lux").GetServerAsync(server.Address, null, CancellationToken.None));
        Assert.Equal("plex_version_unsupported", error.Message);
    }

    /// <summary>
    /// A certificate of <c>plex.tv</c> that this machine does not recognise is not one the user can accept
    /// </summary>
    [Fact]
    public async Task TheCertificateOfPlexTvIsNotOffered()
    {
        using X509Certificate2 certificate = CertificateCheck.CreateCertificate();
        await using LoopbackServer web = await LoopbackServer.StartAsync(
            context => context.Response.WriteAsync(FakePlex.Pin(null)), certificate);
        PlexAccess access = new PlexAccess("lux", new PlexTvAddresses(web.Address, web.Address));
        ControlException error = await Assert.ThrowsAsync<ControlException>(
            () => access.StartPinAsync(CancellationToken.None));
        Assert.Equal("plex_tv_certificate_refused", error.Message);
        Assert.IsNotType<CertificateRefusedException>(error.GetBaseException());
    }

    /// <summary>
    /// The servers that answer on the network are found at the address they answer from, without the players
    /// </summary>
    [Fact]
    public async Task TheServersOfTheNetworkAreFound()
    {
        const string Server =
            "HTTP/1.0 200 OK\r\nContent-Type: plex/media-server\r\nName: Attic: music\r\nPort: 32400\r\n"
            + "Resource-Identifier: a\r\nVersion: 1.43.6\r\n\r\n";
        Assert.Equal(
            [new FoundServer("a", "Attic: music", new Uri("http://127.0.0.1:32400"))],
            await SearchCheck.RunAsync(
                PlexAccess.Search,
                "M-SEARCH * HTTP/1.0",
                Server,
                Server,
                Server.Replace("plex/media-server", "plex/media-player").Replace("Identifier: a", "Identifier: b"),
                "not a server"));
    }

    #endregion
}
