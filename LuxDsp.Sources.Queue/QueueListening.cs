// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Queue;

/// <summary>
/// The listening of the current entry of a queue, across the starts a seek or a player that comes back gives it
/// </summary>
internal sealed class QueueListening
{
    #region Constants

    /// <summary>
    /// The seconds of listening between two progresses
    /// </summary>
    private const double ProgressSeconds = 10;

    #endregion

    #region Fields

    /// <summary>
    /// The seconds heard in the starts before <see cref="_playback"/>
    /// </summary>
    private double _before;

    /// <summary>
    /// The start that is heard
    /// </summary>
    private QueuePlayback? _playback;

    /// <summary>
    /// The seconds heard since <see cref="_playback"/> began
    /// </summary>
    private double _heard;

    /// <summary>
    /// The seconds of listening at the last progress
    /// </summary>
    private double _told;

    #endregion

    #region Public methods

    /// <summary>
    /// Takes the time heard of a start
    /// </summary>
    /// <param name="playback">The start</param>
    /// <param name="seconds">The seconds heard since it began</param>
    /// <returns>Whether a progress is due</returns>
    public bool Take(QueuePlayback playback, double seconds)
    {
        if (playback != this._playback)
        {
            this._before += this._heard;
            this._playback = playback;
        }
        this._heard = seconds;
        if (this.Listened - this._told < ProgressSeconds)
            return false;

        this._told = this.Listened;
        return true;
    }

    #endregion

    #region Properties

    /// <summary>
    /// When the entry began to be heard
    /// </summary>
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// The stage told last
    /// </summary>
    public ListeningStage Stage { get; set; }

    /// <summary>
    /// Whether the music server was last told that the entry is heard
    /// </summary>
    public bool IsHeard => this.Stage is ListeningStage.Started or ListeningStage.Progress;

    /// <summary>
    /// The seconds heard
    /// </summary>
    public double Listened => this._before + this._heard;

    #endregion
}
