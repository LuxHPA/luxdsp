// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxDsp.Server.Data;
using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources;
using LuxDsp.Sources.Jellyfin;
using LuxDsp.Sources.Lms;
using LuxDsp.Sources.OpenSubsonic;
using LuxDsp.Transports.SlimProto;
using LuxHPA.Common.Database;
using Microsoft.Extensions.Logging.Abstractions;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The source of the runtime settings, stored and loaded again
/// </summary>
public sealed class SettingsStoreTests : IDisposable
{
    #region Constants

    /// <summary>
    /// The id of LuxDSP among the devices of the Jellyfin server
    /// </summary>
    private const string DeviceId = "device";

    #endregion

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
        new JellyfinServer(s_server.Address, s_server.AcceptedCertificate, DeviceId),
        new JellyfinLogin("user", "lux", "token"),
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
        ];
        foreach (SourceSettings source in sources)
        {
            await this.StoreAsync(source);
            Assert.Equal(source, (await this.LoadAsync()).Current.Source);
        }
    }

    /// <summary>
    /// The stored password goes only to the address and the user it was stored for: any other needs it again
    /// </summary>
    /// <param name="address">The address of the save</param>
    /// <param name="username">The user of the save</param>
    /// <param name="keeps">Whether the save keeps the stored password</param>
    [Theory]
    [InlineData("https://music.example:8443/library", "lux", true)]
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
    /// The stored token goes only to the address it was stored for: any other needs a login
    /// </summary>
    [Fact]
    public void TheLoginStaysWithItsAddress()
    {
        JellyfinSourceApi api = new JellyfinSourceApi([new JellyfinSourceProvider(NullLogger.Instance)], DeviceId);
        M.SourceUpdate same = new M.SourceUpdate.Jellyfin(s_jellyfin.Server.Address.OriginalString, null, []);
        Assert.Equal(s_jellyfin.Login, ((JellyfinSourceSettings)api.ToDomain(same, s_jellyfin)).Login);
        M.SourceUpdate other = new M.SourceUpdate.Jellyfin("https://other.example", null, []);
        ApiError refused = Assert.Throws<ApiError>(() => api.ToDomain(other, s_jellyfin));
        Assert.Equal("jellyfin_login_required", refused.Code);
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
    /// Loads the settings from the file, as a start of the server does
    /// </summary>
    /// <returns>The store</returns>
    private async Task<SettingsStore> LoadAsync()
    {
        SqliteDatabase database = await this._database.OpenAsync();
        SlimProtoTransport slimProto = new SlimProtoTransport(NullLogger.Instance);
        return await SettingsStore.LoadAsync(
            database,
            [
                new LmsSourceProvider(slimProto, new LmsRadioSourceStore(database), NullLogger.Instance),
                new OpenSubsonicSourceProvider(NullLogger.Instance),
                new JellyfinSourceProvider(NullLogger.Instance),
            ],
            [
                new LmsSourceSettingsRecords(database),
                new OpenSubsonicSourceSettingsRecords(database),
                new JellyfinSourceSettingsRecords(database, DeviceId),
            ]);
    }

    /// <summary>
    /// Stores <paramref name="source"/> in the settings of the file
    /// </summary>
    /// <param name="source">The source</param>
    private async Task StoreAsync(SourceSettings source)
    {
        SettingsStore store = await this.LoadAsync();
        await store.UpdateAsync(current => current with { Source = source });
    }

    #endregion
}
