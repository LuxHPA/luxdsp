// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Ui.Services;

namespace LuxDsp.Server.Admin;

/// <summary>
/// The browser hands a file to the user as a download
/// </summary>
public sealed class FileSaver : IFileSaver
{
    #region Fields

    /// <summary>
    /// The script of the page that starts the download
    /// </summary>
    private readonly PageScript _script;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the saver of a circuit
    /// </summary>
    /// <param name="script">The script of the page that starts the download</param>
    public FileSaver(PageScript script)
    {
        this._script = script;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public Task SaveJsonAsync(string fileName, string json) => this._script.DownloadAsync(fileName, "application/json", json);

    #endregion
}
