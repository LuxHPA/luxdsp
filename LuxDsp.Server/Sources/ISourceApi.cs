// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// A kind of source between the server and the API: the settings both ways, and the routes of its own
/// </summary>
public interface ISourceApi
{
    /// <summary>
    /// The settings of the source as the API shows them, without secrets
    /// </summary>
    /// <param name="settings">The settings, of the kind of this source</param>
    /// <returns>The settings as the API shows them</returns>
    M.SourceSettings ToModel(SourceSettings settings);

    /// <summary>
    /// The settings of a save, with the secrets it leaves out taken from <paramref name="stored"/>
    /// </summary>
    /// <param name="update">The save, of the kind of this source</param>
    /// <param name="stored">The settings of the source in force, of any kind, or <see langword="null"/> without one</param>
    /// <returns>The settings to store</returns>
    /// <exception cref="Settings.SettingsUpdateException">The save leaves out a secret that is not stored</exception>
    /// <exception cref="Api.ApiError">The same, with a code of the source</exception>
    SourceSettings ToDomain(M.SourceUpdate update, SourceSettings? stored);

    /// <summary>
    /// The address of the music server of the source, which tells it from the others of its kind
    /// </summary>
    /// <param name="settings">The settings, of the kind of this source</param>
    /// <returns>The host, or the whole address where the settings have one</returns>
    string Address(SourceSettings settings);

    /// <summary>
    /// Maps the routes of the source among the settings
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    void Map(RouteGroupBuilder session);

    /// <summary>
    /// The kind of the source
    /// </summary>
    string Kind { get; }
}
