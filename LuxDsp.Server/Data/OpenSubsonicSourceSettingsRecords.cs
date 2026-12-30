// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Control;
using LuxDsp.Sources;
using LuxDsp.Sources.OpenSubsonic;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Data;

/// <summary>
/// The settings of an OpenSubsonic source, in the <c>opensubsonic_sources</c> table
/// </summary>
public sealed class OpenSubsonicSourceSettingsRecords : MusicServerSettingsRecords<OpenSubsonicSourceSettings>
{
    #region Constructor

    /// <summary>
    /// Creates the records
    /// </summary>
    /// <param name="database">The database</param>
    public OpenSubsonicSourceSettingsRecords(SqliteDatabase database)
        : base(database)
    {
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override OpenSubsonicSourceSettings Read(SqliteDataReader row, IReadOnlyList<MusicFolder> folders) =>
        new OpenSubsonicSourceSettings(
            new Uri(row.GetString(0)),
            new Credentials(row.GetString(1), row.GetString(2)),
            row.IsDBNull(3) ? null : row.GetString(3),
            folders);

    /// <inheritdoc/>
    protected override IReadOnlyList<object?> Values(OpenSubsonicSourceSettings settings) =>
    [
        settings.Address.OriginalString,
        settings.Credentials.Username,
        settings.Credentials.Password,
        settings.AcceptedCertificate,
    ];

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => OpenSubsonicSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override string Table => "opensubsonic_sources";

    /// <inheritdoc/>
    protected override IReadOnlyList<string> Columns { get; } =
        ["address", "username", "password", "accepted_certificate"];

    #endregion
}
