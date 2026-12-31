// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;

namespace LuxDsp.Engine.Playback;

/// <summary>
/// The volume of the music server during one session of a player: the levels the player takes on its device go back to
/// the music server, and the volumes the music server sets on the stream are told apart from the echoes of those
/// levels. The volume 0 of a new output goes to the music server too. Without a return to the music server the player
/// follows its volume one way, so every volume of the music server is a command. Called from the loop of the session only.
/// </summary>
internal sealed class MusicServerVolume
{
    #region Fields

    /// <summary>
    /// The volume curve of the music server
    /// </summary>
    private readonly VolumeCurve _curve;

    /// <summary>
    /// Where the volumes go to the music server; <see langword="null"/> when it cannot be told any
    /// </summary>
    private readonly IVolumeReturn? _return;

    /// <summary>
    /// The volumes sent whose gain has not come back yet
    /// </summary>
    private readonly VolumeEchoes _echoes;

    /// <summary>
    /// Whether the last volume of the music server held a fixed output level; <see langword="null"/> before the first
    /// </summary>
    private bool? _fixed;

    #endregion

    #region Constructor

    /// <summary>
    /// The volume of a music server of <paramref name="curve"/>, whose levels go back through
    /// <paramref name="volumeReturn"/>
    /// </summary>
    /// <param name="curve">The volume curve of the music server</param>
    /// <param name="volumeReturn">Where the levels of the player go back to the music server, if anywhere</param>
    /// <param name="sessionReturn">
    /// Where the session itself tells the music server its volumes, in place of <paramref name="volumeReturn"/>: it
    /// holds the volume, and takes one also while the music server has no zone of the player
    /// </param>
    public MusicServerVolume(VolumeCurve curve, IVolumeReturn? volumeReturn, IVolumeReturn? sessionReturn)
    {
        this._curve = curve;
        this._return = sessionReturn ?? volumeReturn;
        this._echoes = new VolumeEchoes(curve);
        this.TwoWay = volumeReturn is not null;
        this.Failure = this._return?.Failure ?? new Watch<string?>(null);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Sends the music server the volume its curve adopts for <paramref name="neutralVolume"/>, and waits for its echo
    /// when the music server sends one
    /// </summary>
    /// <param name="neutralVolume">The neutral volume the player reported</param>
    /// <returns>
    /// The volume the music server adopts for it and its gain; <see langword="null"/> when the levels do not go back
    /// </returns>
    public SourceVolume? Send(int neutralVolume)
    {
        if (!this.TwoWay)
            return null;

        SourceVolume adopted = this._curve.Adopt(neutralVolume);
        this.Tell(adopted.NeutralVolume);
        return adopted;
    }

    /// <summary>
    /// Sends the music server volume 0, the one of a new output, and waits for its echo
    /// </summary>
    /// <returns>Whether the volume goes to the music server, which then answers with its echo</returns>
    public bool Reset() => this.Tell(0);

    /// <summary>
    /// Tells a volume the music server sets on the stream: a change between a fixed and an adjustable output level is a
    /// command, and otherwise the larger gain of the two channels tells a command from the echo of a volume sent
    /// </summary>
    /// <param name="volume">The volume of the music server</param>
    /// <returns>What the volume is</returns>
    public VolumeEcho Received(SessionCommand.Volume volume)
    {
        bool? lastFixed = this._fixed;

        this._fixed = volume.Fixed;
        if (lastFixed != volume.Fixed)
            return VolumeEcho.Command;

        return this._echoes.Received(unchecked((int)Math.Max(volume.Left, volume.Right)));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Sends the music server a volume, and waits for its echo when the music server sends one
    /// </summary>
    /// <param name="volume">The volume, 0 to 100</param>
    /// <returns>Whether the music server answers with an echo</returns>
    private bool Tell(int volume)
    {
        if (this._return?.Send(volume) is not int echo)
            return false;

        this._echoes.Sent(echo);
        return true;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Whether the levels of the player go back to the music server
    /// </summary>
    public bool TwoWay { get; }

    /// <summary>
    /// Whether the music server can be told the volume 0 of a new output: there is a way, and the last volume sent
    /// did not fail
    /// </summary>
    public bool TellsNewOutput => this._return is not null && this._return.Failure.Current.Value is null;

    /// <summary>
    /// The volume 0 of the music server and its gain
    /// </summary>
    public SourceVolume Lowest => this._curve.Adopt(0);

    /// <summary>
    /// Becomes the code of the reason when the music server did not take the last volume sent, and
    /// <see langword="null"/> again once it takes one; never published without a way to tell it any
    /// </summary>
    public Watch<string?> Failure { get; }

    #endregion
}
