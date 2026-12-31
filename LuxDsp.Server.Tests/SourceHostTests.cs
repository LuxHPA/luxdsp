// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxDsp.Sources.Plex;
using LuxDsp.Sources.Plex.Tests;
using Microsoft.Extensions.Logging.Abstractions;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The source of the stored settings
/// </summary>
public sealed class SourceHostTests
{
    #region Public methods

    /// <summary>
    /// The token a server renews is there after a restart, and neither the source that runs nor the revision of the
    /// settings change for it
    /// </summary>
    [Fact]
    public async Task ARenewedTokenIsStored()
    {
        using TemporaryDatabase database = new TemporaryDatabase();
        await using FakePlex plex = await FakePlex.StartAsync();
        await plex.WaitAsync();
        plex.Refusal = request =>
            request.Path is FakePlex.Resources or "GET identity" || request.Headers["X-Plex-Token"] == "new"
                ? null
                : 401;
        plex.Answers[FakePlex.Resources] = _ => $"[{FakePlex.Device(FakePlex.Id, "new")}]";
        SettingsStore settings = await database.LoadSettingsAsync();
        await settings.UpdateAsync(current => current with { Source = plex.Settings });
        long revision = settings.Current.Revision;
        using SourceHost host = new SourceHost(
            [new PlexSourceProvider(NullLogger.Instance, plex.PlexTvAddresses)],
            settings,
            NullLogger<SourceHost>.Instance);
        await using ISource source = host.Active!;
        await FakePlex.UntilAsync(() => ((PlexSourceSettings)settings.Current.Source!).Login.ServerToken == "new");
        Assert.Same(source, host.Active);

        RuntimeSettings stored = (await database.LoadSettingsAsync()).Current;
        Assert.Equal(revision, stored.Revision);
        Assert.Equal("new", ((PlexSourceSettings)stored.Source!).Login.ServerToken);
    }

    #endregion
}
