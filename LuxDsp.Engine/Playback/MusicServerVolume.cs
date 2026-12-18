// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;

namespace LuxDsp.Engine.Playback;

/// <summary>
/// The volume of the music server during one session of a player: the levels the player takes on its device go back to
/// the music server, and the volumes the music server sets on the stream are told apart from the echoes of those
/// levels. Without a return to the music server the player follows its volume one way, so every volume of the music
/// server is a command. Called from the loop of the session only.
/// </summary>
internal sealed class MusicServerVolume
{
    #region Fields

    /// <summary>
    /// The volume curve of the music server
    /// </summary>
    private readonly VolumeCurve _curve;

    /// <summary>
    /// Where the levels of the player go back to the music server; <see langword="null"/> when they do not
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
    public MusicServerVolume(VolumeCurve curve, IVolumeReturn? volumeReturn)
    {
        this._curve = curve;
        this._return = volumeReturn;
        this._echoes = new VolumeEchoes(curve);
        this.Failure = volumeReturn?.Failure ?? new Watch<string?>(null);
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
        if (this._return is null)
            return null;

        SourceVolume adopted = this._curve.Adopt(neutralVolume);
        if (this._return.Send(adopted.NeutralVolume) is int echo)
            this._echoes.Sent(echo);

        return adopted;
    }

    /// <summary>
    /// Tells a volume the music server sets on the stream: a change between a fixed and an adjustable output level is a
    /// command, and otherwise the larger gain of the two channels tells a command from the echo of a volume sent
    /// </summary>
    /// <param name="volume">The volume of the music server</param>
    /// <returns>What the volume is</returns>
    public VolumeEcho Received(SessionCommand.Volume volume)
    {
        bool? lastFixed = this._fixed;

        if (this._return is null)
            return VolumeEcho.Command;

        this._fixed = volume.Fixed;
        if (lastFixed != volume.Fixed)
            return VolumeEcho.Command;

        return this._echoes.Received(unchecked((int)Math.Max(volume.Left, volume.Right)));
    }

    #endregion

    #region Properties

    /// <summary>
    /// Whether the levels of the player go back to the music server
    /// </summary>
    public bool TwoWay => this._return is not null;

    /// <summary>
    /// Becomes the code of the reason when the music server did not take the last volume sent, and
    /// <see langword="null"/> again once it takes one; never published when the levels do not go back
    /// </summary>
    public Watch<string?> Failure { get; }

    #endregion
}
