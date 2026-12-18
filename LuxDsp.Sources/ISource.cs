// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources;

/// <summary>
/// A running source: a music server, the stream its players take from it and, when it has one, its control
/// </summary>
public interface ISource : IAsyncDisposable
{
    /// <summary>
    /// Makes a LuxDSP player a player of the source, until the returned player is disposed
    /// </summary>
    /// <param name="player">The player</param>
    /// <returns>The player in the source</returns>
    ISourcePlayer Attach(PlayerIdentity player);

    /// <summary>
    /// The kind of the source
    /// </summary>
    string Kind { get; }

    /// <summary>
    /// The volume curve of the music server, for the device its transport announces
    /// </summary>
    VolumeCurve VolumeCurve { get; }
}

/// <summary>
/// A LuxDSP player in a source: its stream, and where the levels it takes on its device go back
/// </summary>
public interface ISourcePlayer : IDisposable
{
    /// <summary>
    /// Opens a session of the stream of the player
    /// </summary>
    /// <param name="cancellation">Abandons the connection</param>
    /// <returns>The session</returns>
    Task<Session> ConnectAsync(CancellationToken cancellation);

    /// <summary>
    /// Where the levels of the player go back to the music server; <see langword="null"/> when the player follows the
    /// volume of the music server one way
    /// </summary>
    IVolumeReturn? VolumeReturn { get; }
}
