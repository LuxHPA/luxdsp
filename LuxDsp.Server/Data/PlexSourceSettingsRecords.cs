// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Control;
using LuxDsp.Sources.Plex;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The settings of a Plex source, in the <c>plex_sources</c> table
/// </summary>
public sealed class PlexSourceSettingsRecords : MusicServerSettingsRecords<PlexSourceSettings>
{
    #region Fields

    /// <summary>
    /// The id LuxDSP has among the devices of the account
    /// </summary>
    private readonly string _clientId;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the records
    /// </summary>
    /// <param name="database">The database</param>
    /// <param name="clientId">The id LuxDSP has among the devices of the account</param>
    public PlexSourceSettingsRecords(SqliteDatabase database, string clientId)
        : base(database)
    {
        this._clientId = clientId;
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override PlexSourceSettings Read(
        Uri address, string? acceptedCertificate, SqliteDataReader row, IReadOnlyList<MusicFolder> folders) =>
        new PlexSourceSettings(
            new PlexServer(address, acceptedCertificate, row.GetString(0), this._clientId),
            new PlexLogin(row.GetString(1), row.GetString(2)),
            folders);

    /// <inheritdoc/>
    protected override IReadOnlyList<object?> AccessValues(PlexSourceSettings settings) =>
    [
        settings.Server.Id,
        settings.Login.AccountToken,
        settings.Login.ServerToken,
    ];

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => PlexSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override string Table => "plex_sources";

    /// <inheritdoc/>
    protected override IReadOnlyList<string> AccessColumns { get; } =
        ["server_key", "account_token", "server_token"];

    #endregion
}
