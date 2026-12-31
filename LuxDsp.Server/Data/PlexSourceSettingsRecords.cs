// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Control;
using LuxDsp.Sources;
using LuxDsp.Sources.Plex;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The settings of a Plex source, in the <c>plex_sources</c> table, with the other addresses of a server of the account
/// in <c>plex_addresses</c>
/// </summary>
public sealed class PlexSourceSettingsRecords : MusicServerSettingsRecords<PlexSourceSettings>
{
    #region Constants

    /// <summary>
    /// The table of the other addresses
    /// </summary>
    private const string Addresses = "plex_addresses";

    #endregion

    #region Static fields

    /// <summary>
    /// The column of an address
    /// </summary>
    private static readonly string[] s_addressColumns = ["address"];

    #endregion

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

    #region Public methods

    /// <inheritdoc/>
    public override async Task<SourceSettings> ReadAsync(
        SqliteConnection connection, SqliteTransaction? transaction, long settingsId, TransportSettings? transport)
    {
        PlexSourceSettings source =
            (PlexSourceSettings)await base.ReadAsync(connection, transaction, settingsId, transport);
        IReadOnlyList<Uri> others = await ReadListAsync(
            connection, transaction, settingsId, Addresses, s_addressColumns, row => new Uri(row.GetString(0)));
        return source with { Server = source.Server with { OtherAddresses = others } };
    }

    /// <inheritdoc/>
    public override async Task WriteAsync(
        SqliteConnection connection, SqliteTransaction transaction, long settingsId, SourceSettings settings)
    {
        await base.WriteAsync(connection, transaction, settingsId, settings);
        foreach (Uri address in ((PlexSourceSettings)settings).Server.OtherAddresses)
        {
            await InsertAsync(
                connection, transaction, settingsId, Addresses, s_addressColumns, [address.OriginalString]);
        }
    }

    /// <inheritdoc/>
    public override async Task DeleteAsync(SqliteConnection connection, SqliteTransaction transaction, long settingsId)
    {
        await base.DeleteAsync(connection, transaction, settingsId);
        await DeleteAsync(connection, transaction, settingsId, Addresses);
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
