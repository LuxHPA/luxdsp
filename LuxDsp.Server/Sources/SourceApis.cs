// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Api;
using LuxDsp.Sources;
using LuxHPA.Api.Json;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// The sources between the server and the API, each found by its kind
/// </summary>
public sealed class SourceApis
{
    #region Fields

    /// <summary>
    /// The sources by kind
    /// </summary>
    private readonly Dictionary<string, ISourceApi> _sources;

    #endregion

    #region Constructor

    /// <summary>
    /// The sources of <paramref name="sources"/>
    /// </summary>
    /// <param name="sources">The sources, one per kind</param>
    public SourceApis(IEnumerable<ISourceApi> sources)
    {
        this._sources = sources.ToDictionary(source => source.Kind);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The settings of a source as the API shows them, without secrets
    /// </summary>
    /// <param name="settings">The settings, or <see langword="null"/> without a source</param>
    /// <returns>The settings as the API shows them, or <see langword="null"/> without a source</returns>
    public M.SourceSettings? ToModel(SourceSettings? settings) => settings is null ? null : this._sources[settings.Kind].ToModel(settings);

    /// <summary>
    /// The settings of a save, with the secrets it leaves out taken from <paramref name="stored"/>
    /// </summary>
    /// <param name="update">The save</param>
    /// <param name="stored">The settings of the source in force, or <see langword="null"/> without one</param>
    /// <returns>The settings to store</returns>
    /// <exception cref="ApiError">The save names a source the server does not have</exception>
    /// <exception cref="Settings.SettingsUpdateException">The save leaves out a secret that is not stored</exception>
    public SourceSettings ToDomain(M.SourceUpdate update, SourceSettings? stored)
    {
        string kind = ApiJsonContext.Default.SourceUpdate.PolymorphismOptions!.DerivedTypes
            .Single(derived => derived.DerivedType == update.GetType()).TypeDiscriminator!.ToString()!;
        if (!this._sources.TryGetValue(kind, out ISourceApi? source))
            throw ApiError.BadField("source");

        return source.ToDomain(update, stored);
    }

    /// <summary>
    /// The music server of a source, which the images of its control belong to: its kind and its address
    /// </summary>
    /// <param name="settings">The settings of the source</param>
    /// <returns>The music server</returns>
    public string MusicServer(SourceSettings settings) =>
        $"{settings.Kind}\n{this._sources[settings.Kind].Address(settings)}";

    /// <summary>
    /// Maps the routes of every source among the settings
    /// </summary>
    /// <param name="session">The group of the routes that need a session</param>
    public void Map(RouteGroupBuilder session)
    {
        foreach (ISourceApi source in this._sources.Values)
            source.Map(session);
    }

    #endregion
}
