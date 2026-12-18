// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Lms.Tests;

/// <summary>
/// The JSON fixtures under <c>Fixtures/</c>, captured from Lyrion Music Server 9.1.2 (Docker image
/// <c>lmscommunity/lyrionmusicserver:9.1.2</c>) with a synthetic library of three tracks and two synthetic SlimProto
/// players, then sanitized: the Cometd client id is <c>1a2b3c4d</c>, the server uuid is zeroed and the addresses
/// are private ones. The Perl encoder writes a scalar as a number or as a string depending on its last use at run
/// time, so the fixtures carry both forms as LMS sent them.
/// </summary>
internal static class Fixture
{
    #region Public methods

    /// <summary>
    /// The text of a fixture
    /// </summary>
    /// <param name="name">The path of the fixture under <c>Fixtures/</c>, such as <c>JsonRpc/status.json</c></param>
    /// <returns>The content of the file</returns>
    public static string Text(string name)
    {
        return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
    }

    #endregion
}
