// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Control;
using LuxDsp.Sources.Jellyfin;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The settings of a Jellyfin source, in the <c>jellyfin_sources</c> table
/// </summary>
public sealed class JellyfinSourceSettingsRecords : MusicServerSettingsRecords<JellyfinSourceSettings>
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

    #region Protected methods

    /// <inheritdoc/>
    protected override JellyfinSourceSettings Read(
        Uri address, string? acceptedCertificate, SqliteDataReader row, IReadOnlyList<MusicFolder> folders) =>
        new JellyfinSourceSettings(
            new JellyfinServer(address, acceptedCertificate, this._deviceId),
            new JellyfinLogin(row.GetString(0), row.GetString(1), row.GetString(2)),
            folders);

    /// <inheritdoc/>
    protected override IReadOnlyList<object?> AccessValues(JellyfinSourceSettings settings) =>
    [
        settings.Login.UserId,
        settings.Login.Username,
        settings.Login.Token,
    ];

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => JellyfinSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override string Table => "jellyfin_sources";

    /// <inheritdoc/>
    protected override IReadOnlyList<string> AccessColumns { get; } =
        ["user_key", "username", "token"];

    #endregion
}
