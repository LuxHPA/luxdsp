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
    protected override PlexSourceSettings Read(SqliteDataReader row, IReadOnlyList<MusicFolder> folders) =>
        new PlexSourceSettings(
            new PlexServer(
                new Uri(row.GetString(0)),
                row.IsDBNull(1) ? null : row.GetString(1),
                row.GetString(2),
                row.GetString(3),
                this._clientId),
            row.IsDBNull(4) ? null : new PlexLogin(row.GetString(4), row.GetString(5)),
            folders);

    /// <inheritdoc/>
    protected override IReadOnlyList<object?> Values(PlexSourceSettings settings) =>
    [
        settings.Server.Address.OriginalString,
        settings.Server.AcceptedCertificate,
        settings.Server.Id,
        settings.Server.Name,
        settings.Login?.AccountToken,
        settings.Login?.ServerToken,
    ];

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => PlexSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override string Table => "plex_sources";

    /// <inheritdoc/>
    protected override IReadOnlyList<string> Columns { get; } =
        ["address", "accepted_certificate", "server_key", "server_name", "account_token", "server_token"];

    #endregion
}
