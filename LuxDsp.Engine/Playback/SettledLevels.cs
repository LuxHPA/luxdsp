// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;
using System.Diagnostics;

namespace LuxDsp.Engine.Playback;

/// <summary>
/// Tells the level a music server is set to from the one it held, for a music server that cannot be told a volume. A
/// level counts once it has stood for <see cref="s_settling"/>: a fade passes through many levels and ends at the one
/// held. Volume 0 is neither, as it is where the fades of a pause and of a mute end. Called from the loop of the
/// session only.
/// </summary>
internal sealed class SettledLevels
{
    #region Static fields

    /// <summary>
    /// How long a level stands to count; the fades of LMS change it every 50 ms
    /// </summary>
    private static readonly TimeSpan s_settling = TimeSpan.FromSeconds(1);

    #endregion

    #region Fields

    /// <summary>
    /// The first level that stood
    /// </summary>
    private SessionCommand.Volume? _held;

    /// <summary>
    /// The last level received
    /// </summary>
    private SessionCommand.Volume? _last;

    /// <summary>
    /// When <see cref="_last"/> was received, as a <see cref="Stopwatch"/> timestamp
    /// </summary>
    private long _since;

    #endregion

    #region Public methods

    /// <summary>
    /// Records a level of the music server
    /// </summary>
    /// <param name="level">The level</param>
    public void Received(SessionCommand.Volume level)
    {
        if (level == this._last)
            return;

        // The level before counts when it stood until now
        this.Chosen();
        this._last = level;
        this._since = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// The level the music server was set to: one that stands and differs from the first that stood
    /// </summary>
    /// <returns>The level; <see langword="null"/> while the music server holds the first one, or fades</returns>
    public SessionCommand.Volume? Chosen()
    {
        if (this._last is not SessionCommand.Volume level
            || level.NeutralVolume == 0
            || Stopwatch.GetElapsedTime(this._since) < s_settling)
            return null;

        this._held ??= level;
        return level == this._held ? null : level;
    }

    /// <summary>
    /// Forgets the level held: the last one received is the next to count
    /// </summary>
    public void Restart() => this._held = null;

    #endregion

    #region Properties

    /// <summary>
    /// The music server sent an adjustable level
    /// </summary>
    public bool Heard => this._last is not null;

    #endregion
}
