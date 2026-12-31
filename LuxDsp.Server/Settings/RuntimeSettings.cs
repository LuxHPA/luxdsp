// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using LuxDsp.Sources;

namespace LuxDsp.Server.Settings;

/// <summary>
/// Settings that can change while the server runs, as the database stores them
/// </summary>
/// <param name="Revision">Revision for optimistic concurrency: an update must carry the current one</param>
/// <param name="Source">
/// The music server the players play from, with its stream and its control; <see langword="null"/> until one is
/// configured
/// </param>
/// <param name="MaxPipelines">Maximum number of concurrent audio pipelines</param>
/// <param name="Engine">How SoX runs the playback chains</param>
public sealed record RuntimeSettings(
    long Revision,
    SourceSettings? Source,
    ulong MaxPipelines,
    EngineSettings Engine)
{
    #region Properties

    /// <summary>
    /// The music server proposed to the user, until another source is stored; <see langword="null"/> without one
    /// </summary>
    public ProposedSource? Proposed { get; init; }

    #endregion
}

/// <summary>
/// A music server on this machine that the user has yet to enter
/// </summary>
/// <param name="Kind">Its kind</param>
/// <param name="Address">Its address</param>
public sealed record ProposedSource(string Kind, Uri Address);
