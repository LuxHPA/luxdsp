// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Sources;
using LuxDsp.Sources.Jellyfin;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The settings of a Jellyfin source, in the <c>jellyfin_sources</c> table
/// </summary>
public sealed class JellyfinSourceSettingsRecords : MusicServerSettingsRecords
{
    #region Fields

    /// <summary>
    /// The id LuxDSP has among the devices of the server
    /// </summary>
    private readonly string _deviceId;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the records
    /// </summary>
    /// <param name="database">The database</param>
    /// <param name="deviceId">The id LuxDSP has among the devices of the server</param>
    public JellyfinSourceSettingsRecords(SqliteDatabase database, string deviceId)
        : base(database)
    {
        this._deviceId = deviceId;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override async Task<SourceSettings> ReadAsync(
        SqliteConnection connection, SqliteTransaction? transaction, long settingsId, TransportSettings? transport)
    {
        JellyfinSourceSettings source = await this.ReadRowAsync(
            connection,
            transaction,
            settingsId,
            "address, accepted_certificate, user_key, username, token",
            row => new JellyfinSourceSettings(
                new JellyfinServer(
                    new Uri(row.GetString(0)), row.IsDBNull(1) ? null : row.GetString(1), this._deviceId),
                new JellyfinLogin(row.GetString(2), row.GetString(3), row.GetString(4)),
                []));
        return source with { MusicFolders = await ReadLibrariesAsync(connection, transaction, settingsId) };
    }

    /// <inheritdoc/>
    public override async Task WriteAsync(
        SqliteConnection connection, SqliteTransaction transaction, long settingsId, SourceSettings settings)
    {
        JellyfinSourceSettings source = (JellyfinSourceSettings)settings;
        await using SqliteCommand command = Command(
            connection,
            transaction,
            @"INSERT INTO jellyfin_sources (settings_id, address, accepted_certificate, user_key, username, token)
            VALUES ($settings, $address, $certificate, $user, $username, $token)",
            new CommandParameter("$settings", settingsId),
            new CommandParameter("$address", source.Server.Address.OriginalString),
            new CommandParameter("$certificate", source.Server.AcceptedCertificate),
            new CommandParameter("$user", source.Login.UserId),
            new CommandParameter("$username", source.Login.Username),
            new CommandParameter("$token", source.Login.Token));
        await command.ExecuteNonQueryAsync();
        await WriteLibrariesAsync(connection, transaction, settingsId, source.MusicFolders);
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => JellyfinSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override string Table => "jellyfin_sources";

    #endregion
}
