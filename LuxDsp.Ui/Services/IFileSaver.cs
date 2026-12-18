// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Ui.Services;

/// <summary>
/// Hands a file the interface produced to the user: a download in a browser, a saved file in an app
/// </summary>
public interface IFileSaver
{
    /// <summary>
    /// Hands a JSON text to the user as a file
    /// </summary>
    /// <param name="fileName">The name of the file</param>
    /// <param name="json">The content</param>
    /// <returns>A task that completes when the file was handed over</returns>
    Task SaveJsonAsync(string fileName, string json);
}
