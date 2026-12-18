// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources;

/// <summary>
/// Where the levels a player takes on its device go back to the music server
/// </summary>
public interface IVolumeReturn
{
    /// <summary>
    /// Becomes the code of the reason when the music server did not take the last volume sent, and
    /// <see langword="null"/> again once it takes one
    /// </summary>
    Watch<string?> Failure { get; }

    /// <summary>
    /// Sends the music server a volume on its curve
    /// </summary>
    /// <param name="volume">The volume, 0 to 100</param>
    /// <returns>
    /// The volume whose gain the music server sends back on the stream for it; <see langword="null"/> when it sends
    /// none
    /// </returns>
    int? Send(int volume);
}

/// <summary>
/// A LuxDSP player known to the control of a music server, until disposed: the control finds the player by its
/// identity, and takes its volumes
/// </summary>
public interface IPlayerLink : IVolumeReturn, IDisposable;
