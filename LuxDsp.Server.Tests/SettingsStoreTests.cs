// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Data;
using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources;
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
    #region Static fields

    /// <summary>
    /// The settings of an OpenSubsonic source with two of the libraries of its server
    /// </summary>
    private static readonly OpenSubsonicSourceSettings s_server = new OpenSubsonicSourceSettings(
        new Uri("https://music.example:8443/library"),
        new Credentials("lux", "password"),
        new string('A', 64),
        [new MusicFolder("7", "Jazz"), new MusicFolder("2", "Classical")]);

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
    public async Task AnOpenSubsonicSourceComesBackAsStored()
    {
        await this.StoreAsync(new LmsSourceSettings("lms.example", new SlimProtoSettings(3483), null));
        await this.StoreAsync(s_server);
        Assert.Equal(s_server, (await this.LoadAsync()).Current.Source);

        OpenSubsonicSourceSettings fewer = s_server with { MusicFolders = [s_server.MusicFolders[1]] };
        await this.StoreAsync(fewer);
        Assert.Equal(fewer, (await this.LoadAsync()).Current.Source);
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
            ],
            [new LmsSourceSettingsRecords(database), new OpenSubsonicSourceSettingsRecords(database)]);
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
