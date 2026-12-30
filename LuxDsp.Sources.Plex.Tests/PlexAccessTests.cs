// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Tests;

namespace LuxDsp.Sources.Plex.Tests;

/// <summary>
/// The login through <c>plex.tv</c> and the choice of the address of a server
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
        server.Answers["POST plex.tv/api/v2/pins"] = _ => """{"id":7,"code":"AB2D","authToken":null}""";
        PlexPin pin = await access.StartPinAsync(CancellationToken.None);
        Assert.Equal("AB2D", pin.Code);

        server.Answers["GET plex.tv/api/v2/pins/7"] = _ => """{"id":7,"code":"AB2D","authToken":null}""";
        Assert.Null(await access.FinishPinAsync(pin.Id, CancellationToken.None));
        server.Answers["GET plex.tv/api/v2/pins/7"] = _ => """{"id":7,"code":"AB2D","authToken":"given"}""";
        Assert.Equal("given", await access.FinishPinAsync(pin.Id, CancellationToken.None));
        Assert.All(
            server.Requests.Where(request => request.Path.Contains("pins")),
            request => Assert.Equal("lux", request.Headers["X-Plex-Client-Identifier"]));

        server.Refusal = _ => 404;
        ControlException error = await Assert.ThrowsAsync<ControlException>(
            () => access.FinishPinAsync(pin.Id, CancellationToken.None));
        Assert.Equal("plex_pin_expired", error.Message);
    }

    /// <summary>
    /// Of the devices of the account only the servers are listed, and the address chosen is the best at which that
    /// server answers: a closed port and another server are passed over, and a relay comes last
    /// </summary>
    [Fact]
    public async Task TheServerIsReachedAtItsBestAddress()
    {
        await using FakePlex server = await FakePlex.StartAsync();
        await using FakePlex other = await FakePlex.StartAsync();
        other.Answers["GET identity"] = _ => FakePlex.Container("\"machineIdentifier\":\"x\",\"version\":\"1.43.6\"");
        server.Answers["GET plex.tv/api/v2/resources"] = _ =>
            $$"""
            [{"name":"Phone","clientIdentifier":"p","provides":"client,player","accessToken":"t","connections":[]},
            {"name":"Home","clientIdentifier":"{{FakePlex.Id}}","provides":"server","owned":true,
            "accessToken":"{{FakePlex.ServerToken}}","httpsRequired":true,"connections":[
            {"uri":"{{server.Address}}?relay","address":"r","port":1,"local":false,"relay":true},
            {"uri":"{{server.Address}}","address":"a","port":1,"local":false,"relay":false},
            {"uri":"http://127.0.0.1:1","address":"127.0.0.1","port":1,"local":true,"relay":false},
            {"uri":"{{other.Address}}","address":"b","port":1,"local":true,"relay":false}]}]
            """;
        PlexAccess access = new PlexAccess("lux", server.PlexTvAddresses);
        PlexAccountServer found = Assert.Single(
            await access.GetServersAsync(FakePlex.AccountToken, CancellationToken.None));
        Assert.Equal(PlexReach.Relayed, found.Addresses.Single(address => address.Address.Query.Length > 0).Reach);
        PlexServer chosen = await access.ConnectAsync(found, null, CancellationToken.None);
        Assert.Equal(server.Settings.Server, chosen);
        Assert.Equal(
            ["One", "Two"],
            (await access.ReadMusicFoldersAsync(chosen, found.Login, CancellationToken.None))
            .Select(folder => folder.Name));

        server.Answers["GET identity"] = _ => FakePlex.Identity("1.40.0.1-abc");
        ControlException error = await Assert.ThrowsAsync<ControlException>(
            () => access.ConnectAsync(found, null, CancellationToken.None));
        Assert.Equal("plex_version_unsupported", error.Message);
    }

    #endregion
}
