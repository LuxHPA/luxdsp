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
    protected override OpenSubsonicSourceSettings Read(
        Uri address, string? acceptedCertificate, SqliteDataReader row, IReadOnlyList<MusicFolder> folders) =>
        new OpenSubsonicSourceSettings(
            address,
            new Credentials(row.GetString(0), row.GetString(1)),
            acceptedCertificate,
            folders);

    /// <inheritdoc/>
    protected override IReadOnlyList<object?> AccessValues(OpenSubsonicSourceSettings settings) =>
    [
        settings.Credentials.Username,
        settings.Credentials.Password,
    ];

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => OpenSubsonicSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override string Table => "opensubsonic_sources";

    /// <inheritdoc/>
    protected override IReadOnlyList<string> AccessColumns { get; } = ["username", "password"];

    #endregion
}
