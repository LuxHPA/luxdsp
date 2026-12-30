// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Server.Data;
using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxDsp.Sources.Lms;
using LuxDsp.Transports.SlimProto;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The source of the runtime settings, stored and loaded again
/// </summary>
public sealed class SettingsStoreTests : IDisposable
{
    #region Fields

    /// <summary>
    /// The database of the test
    /// </summary>
    private readonly TemporaryDatabase _database = new TemporaryDatabase();

    #endregion

    #region Public methods

    /// <summary>
    /// A source without a transport comes back as it was stored, over a source that had one
    /// </summary>
    [Fact]
    public async Task ASourceWithoutATransportComesBackAsStored()
    {
        await this.StoreAsync(new StreamedSettings("lms.example", new SlimProtoSettings(3483)));
        SourceSettings streamless = new StreamedSettings("https://music.example:8443/library", null);
        await this.StoreAsync(streamless);

        Assert.Equal(streamless, (await this.LoadAsync()).Current.Source);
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
        return await SettingsStore.LoadAsync(database, [new StreamedProvider()], [new StreamedRecords(database)]);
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

    #region Nested classes

    /// <summary>
    /// The settings of a source whose transport is optional, under a kind the schema has
    /// </summary>
    /// <param name="Address">The address of the music server</param>
    /// <param name="Transport">The transport, or <see langword="null"/> without one</param>
    private sealed record StreamedSettings(string Address, TransportSettings? Transport) : SourceSettings
    {
        /// <inheritdoc/>
        public override string Kind => LmsSourceProvider.SourceKind;
    }

    /// <summary>
    /// The provider of <see cref="StreamedSettings"/>, which takes them all and starts none
    /// </summary>
    private sealed class StreamedProvider : ISourceProvider
    {
        #region Public methods

        /// <inheritdoc/>
        public ISource Start(SourceSettings settings) => throw new NotSupportedException();

        /// <inheritdoc/>
        public string? Problem(SourceSettings settings) => null;

        #endregion

        #region Properties

        /// <inheritdoc/>
        public string Kind => LmsSourceProvider.SourceKind;

        /// <inheritdoc/>
        public string Name => "Streamed";

        /// <inheritdoc/>
        public IReadOnlyList<TransportKind> Transports => [];

        #endregion
    }

    /// <summary>
    /// The records of <see cref="StreamedSettings"/>, with the address in the column of the host
    /// </summary>
    /// <param name="database">The database</param>
    private sealed class StreamedRecords(SqliteDatabase database) : SourceSettingsRecords(database)
    {
        #region Public methods

        /// <inheritdoc/>
        public override async Task<SourceSettings> ReadAsync(
            SqliteConnection connection, SqliteTransaction? transaction, long settingsId, TransportSettings? transport)
        {
            await using SqliteCommand command = Command(connection, transaction, "SELECT host FROM lms_sources");
            return new StreamedSettings((string)(await command.ExecuteScalarAsync())!, transport);
        }

        /// <inheritdoc/>
        public override TransportSettings? TransportOf(SourceSettings settings) =>
            ((StreamedSettings)settings).Transport;

        /// <inheritdoc/>
        public override async Task WriteAsync(
            SqliteConnection connection, SqliteTransaction transaction, long settingsId, SourceSettings settings)
        {
            await using SqliteCommand command = Command(
                connection,
                transaction,
                "INSERT INTO lms_sources (settings_id, host) VALUES ($settings, $host)",
                new CommandParameter("$settings", settingsId),
                new CommandParameter("$host", ((StreamedSettings)settings).Address));
            await command.ExecuteNonQueryAsync();
        }

        /// <inheritdoc/>
        public override async Task DeleteAsync(
            SqliteConnection connection, SqliteTransaction transaction, long settingsId)
        {
            await using SqliteCommand command = Command(connection, transaction, "DELETE FROM lms_sources");
            await command.ExecuteNonQueryAsync();
        }

        #endregion

        #region Properties

        /// <inheritdoc/>
        public override string Kind => LmsSourceProvider.SourceKind;

        #endregion
    }

    #endregion
}
