// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources;
using LuxDsp.Sources.Jellyfin;
using LuxDsp.Sources.Lms;
using LuxDsp.Sources.OpenSubsonic;
using LuxDsp.Sources.Plex;
using LuxDsp.Sources.Queue;
using LuxDsp.Transports.SlimProto;
using Microsoft.Extensions.Logging.Abstractions;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The source of the runtime settings, stored and loaded again
/// </summary>
public sealed class SettingsStoreTests : IDisposable
{
    #region Static fields

    /// <summary>
    /// The settings of an OpenSubsonic source with two of the libraries of its server
    /// </summary>
    private static readonly OpenSubsonicSourceSettings s_server = new OpenSubsonicSourceSettings(
        new Uri("https://music.example:8443/library"),
        new Credentials("lux", "password"),
        new string('A', 64),
        [new MusicFolder("7", "Jazz"), new MusicFolder("2", "Classical")]);

    /// <summary>
    /// The settings of a Jellyfin source with the same libraries
    /// </summary>
    private static readonly JellyfinSourceSettings s_jellyfin = new JellyfinSourceSettings(
        new JellyfinServer(s_server.Address, s_server.AcceptedCertificate, TemporaryDatabase.DeviceId),
        new JellyfinLogin("user", "lux", "token"),
        s_server.MusicFolders);

    /// <summary>
    /// The settings of a Plex source with the same libraries
    /// </summary>
    private static readonly PlexSourceSettings s_plex = new PlexSourceSettings(
        new PlexServer(s_server.Address, s_server.AcceptedCertificate, "key", TemporaryDatabase.DeviceId),
        new PlexLogin("account", "server"),
        s_server.MusicFolders);

    #endregion

    #region Fields

    /// <summary>
    /// The database of the test
    /// </summary>
    private readonly TemporaryDatabase _database = new TemporaryDatabase();

    #endregion

    #region Public methods

    /// <summary>
    /// A source without a transport comes back as it was stored, over a source that had one and over its own libraries
    /// </summary>
    [Fact]
    public async Task ASourceComesBackAsStored()
    {
        IReadOnlyList<MusicFolder> one = [s_server.MusicFolders[1]];
        SourceSettings[] sources =
        [
            new LmsSourceSettings("lms.example", new SlimProtoSettings(3483), null),
            s_server,
            s_server with { MusicFolders = one },
            s_jellyfin,
            s_jellyfin with { MusicFolders = one },
            s_plex,
            s_plex with
            {
                Server = s_plex.Server with
                {
                    OtherAddresses = [new Uri("https://b.example:32400"), new Uri("https://a.example:32400")],
                },
            },
            s_plex with { MusicFolders = one },
        ];
        foreach (SourceSettings source in sources)
        {
            await this.StoreAsync(source);
            Assert.Equal(source, (await this._database.LoadSettingsAsync()).Current.Source);
        }
    }

    /// <summary>
    /// The music server proposed to the user stays over a save of the other settings, and goes with the save of another
    /// source
    /// </summary>
    [Fact]
    public async Task AProposedSourceStaysUntilAnotherIsStored()
    {
        ProposedSource proposed = new ProposedSource(JellyfinSourceProvider.SourceKind, new Uri("http://127.0.0.1:8096"));
        await this.StoreAsync(s_server);
        SettingsStore store = await this._database.LoadSettingsAsync();
        await store.UpdateAsync(current => current with { Proposed = proposed });
        await store.UpdateAsync(current => current with { MaxPipelines = current.MaxPipelines + 1 });

        SettingsStore loaded = await this._database.LoadSettingsAsync();
        Assert.Equal(proposed, loaded.Current.Proposed);
        Assert.Equal(s_server, loaded.Current.Source);

        await this.StoreAsync(s_jellyfin);
        Assert.Null((await this._database.LoadSettingsAsync()).Current.Proposed);
    }

    /// <summary>
    /// The stored password goes only to the address and the user it was stored for: any other needs it again
    /// </summary>
    /// <param name="address">The address of the save</param>
    /// <param name="username">The user of the save</param>
    /// <param name="keeps">Whether the save keeps the stored password</param>
    [Theory]
    [InlineData("https://music.example:8443/library", "lux", true)]
    [InlineData("https://music.example:8443/library/", "lux", true)]
    [InlineData("https://music.example:8443/library", "other", false)]
    [InlineData("https://music.example/library", "lux", false)]
    [InlineData("http://music.example:8443/library", "lux", false)]
    [InlineData("https://other.example:8443/library", "lux", false)]
    public void ThePasswordStaysWithItsAddress(string address, string username, bool keeps)
    {
        OpenSubsonicSourceApi api = new OpenSubsonicSourceApi(
            [new OpenSubsonicSourceProvider(NullLogger.Instance)]);
        M.SourceUpdate update =
            new M.SourceUpdate.OpenSubsonic(address, new M.CredentialsUpdate(username), null, []);
        if (keeps)
            Assert.Equal(
                s_server.Credentials, ((OpenSubsonicSourceSettings)api.ToDomain(update, s_server)).Credentials);
        else
            Assert.Throws<SettingsUpdateException>(() => api.ToDomain(update, s_server));
    }

    /// <summary>
    /// A save keeps the login stored for its address; at any other address, and over another kind of source, it needs
    /// one
    /// </summary>
    [Fact]
    public void TheLoginStaysWithItsAddress()
    {
        MusicFolder chosen = s_server.MusicFolders[1];
        M.MusicLibrary[] libraries = [new M.MusicLibrary(chosen.Id, chosen.Name)];
        (ISourceApi Api, MusicServerSettings Stored, Func<string, M.SourceUpdate> Update)[] sources =
        [
            (new JellyfinSourceApi([new JellyfinSourceProvider(NullLogger.Instance)], TemporaryDatabase.DeviceId),
                s_jellyfin,
                address => new M.SourceUpdate.Jellyfin(address, s_server.AcceptedCertificate, libraries)),
            (new PlexSourceApi(
                [new PlexSourceProvider(NullLogger.Instance)], new PlexAccess(TemporaryDatabase.DeviceId)),
                s_plex,
                address => new M.SourceUpdate.Plex(address, s_server.AcceptedCertificate, libraries)),
        ];
        foreach ((ISourceApi api, MusicServerSettings stored, Func<string, M.SourceUpdate> update) in sources)
        {
            M.SourceUpdate same = update(s_server.Address.OriginalString);
            Assert.Equal(stored with { MusicFolders = [chosen] }, api.ToDomain(same, stored));
            api.ToDomain(update($"{s_server.Address}/"), stored);
            ApiError[] refused =
            [
                Assert.Throws<ApiError>(() => api.ToDomain(update("https://other.example"), stored)),
                Assert.Throws<ApiError>(() => api.ToDomain(same, s_server)),
            ];
            Assert.All(refused, error => Assert.Equal($"{api.Kind}_login_required", error.Code));
        }
    }

    /// <summary>
    /// Deletes the database
    /// </summary>
    public void Dispose()
    {
        this._database.Dispose();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Stores <paramref name="source"/> in the settings of the file
    /// </summary>
    /// <param name="source">The source</param>
    private async Task StoreAsync(SourceSettings source)
    {
        SettingsStore store = await this._database.LoadSettingsAsync();
        await store.UpdateAsync(current => current with { Source = source });
    }

    #endregion
}
