// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Engine.Sources;

/// <summary>
/// A track whose bytes the music server sends on its own, through the stream its transport hands over
/// </summary>
internal sealed class PushedSource : StreamSource
{
    #region Constructor

    /// <summary>
    /// A source that reads <paramref name="audio"/> and owns it
    /// </summary>
    /// <param name="audio">The bytes of the track</param>
    /// <param name="cancel">Stops every read</param>
    public PushedSource(Stream audio, CancellationToken cancel)
        : base(audio, cancel)
    {
    }

    #endregion
}
