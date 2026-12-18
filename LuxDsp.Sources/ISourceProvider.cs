// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources;

/// <summary>
/// A kind of source, registered as a service: LuxDSP takes the provider of the kind of the stored source
/// </summary>
public interface ISourceProvider
{
    /// <summary>
    /// Starts a source that connects to its music server in the background, and keeps connecting until it is disposed
    /// </summary>
    /// <param name="settings">The settings of the source, of the kind of the provider, without a problem</param>
    /// <returns>The source</returns>
    ISource Start(SourceSettings settings);

    /// <summary>
    /// Why <paramref name="settings"/> are not valid for this kind of source, or <see langword="null"/> when they are
    /// </summary>
    /// <param name="settings">The settings of the source</param>
    /// <returns>The problem, or <see langword="null"/></returns>
    string? Problem(SourceSettings settings);

    /// <summary>
    /// The kind of the sources, as the settings name it
    /// </summary>
    string Kind { get; }

    /// <summary>
    /// The name of the music server, as the interfaces show it
    /// </summary>
    string Name { get; }

    /// <summary>
    /// The stream transports the sources take
    /// </summary>
    IReadOnlyList<TransportKind> Transports { get; }
}

/// <summary>
/// A stream transport a source can use
/// </summary>
/// <param name="Kind">The kind of the transport, as the settings name it</param>
public sealed record TransportKind(string Kind);
