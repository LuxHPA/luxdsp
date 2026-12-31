// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;

namespace LuxDsp.Engine.Playback;

/// <summary>
/// What a volume the music server sets is, once the volumes sent to it are taken into account
/// </summary>
internal enum VolumeEcho
{
    /// <summary>
    /// A volume the music server sets: none of those sent, or older than every one waiting
    /// </summary>
    Command,

    /// <summary>
    /// The music server took a volume sent before the latest one, or repeats the last one it took
    /// </summary>
    Echo,

    /// <summary>
    /// The music server took the latest volume sent
    /// </summary>
    Confirmation,
}

/// <summary>
/// The volumes sent to a music server whose gain has not come back yet, oldest first, on the curve of the music server.
/// Not thread-safe: callers that share an instance serialize the calls.
/// </summary>
/// <remarks>
/// A music server answers a volume it is sent with the gain of that volume on its curve: LMS twice when its volume
/// changes, with the balance applied to one channel only, so the larger gain of the two channels is that of the volume;
/// Roon once. The volumes come back in the order they were sent; one sent after a newer one was recorded may never be
/// sent at all, when only the latest of those waiting goes.
/// </remarks>
internal sealed class VolumeEchoes
{
    #region Constants

    /// <summary>
    /// Volumes kept for their echoes; older ones are forgotten
    /// </summary>
    private const int Depth = 64;

    #endregion

    #region Fields

    /// <summary>
    /// The curve of the music server
    /// </summary>
    private readonly VolumeCurve _curve;

    /// <summary>
    /// The volumes waiting for their echo, oldest first
    /// </summary>
    private readonly List<int> _sent = new List<int>(Depth);

    /// <summary>
    /// The gain of the last volume that came back, for its repeat
    /// </summary>
    private int? _repeat;

    #endregion

    #region Constructor

    /// <summary>
    /// No volume sent yet to a music server of <paramref name="curve"/>
    /// </summary>
    /// <param name="curve">The curve of the music server</param>
    public VolumeEchoes(VolumeCurve curve)
    {
        this._curve = curve;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Records <paramref name="volume"/> as sent to the music server. The same volume sent again right after has the
    /// same echo.
    /// </summary>
    /// <param name="volume">The volume whose gain the music server answers with, 0 to 100</param>
    public void Sent(int volume)
    {
        if (this._sent.Count > 0 && this._sent[this._sent.Count - 1] == volume)
            return;

        if (this._sent.Count == Depth)
            this._sent.RemoveAt(0);

        this._sent.Add(volume);
    }

    /// <summary>
    /// Tells a gain of the music server from a volume it sets. The echo of a volume forgets it with every older one.
    /// </summary>
    /// <param name="gainQ16_16">The larger Q16.16 gain of the two channels</param>
    /// <returns>What the gain is</returns>
    public VolumeEcho Received(int gainQ16_16)
    {
        int? last = this._repeat;
        int index = 0;

        this._repeat = null;
        // The only volume waiting, sent again after it came back: the music server holds it, whichever its answer is to
        bool sentAgain = this._sent.Count == 1 && this._curve.GainForVolume(this._sent[0]) == gainQ16_16;
        if (last == gainQ16_16 && !sentAgain)
            return VolumeEcho.Echo;

        while (index < this._sent.Count && this._curve.GainForVolume(this._sent[index]) != gainQ16_16)
            index++;

        if (index == this._sent.Count)
            return VolumeEcho.Command;

        bool latest = index + 1 == this._sent.Count;
        this._sent.RemoveRange(0, index + 1);
        this._repeat = gainQ16_16;
        return latest ? VolumeEcho.Confirmation : VolumeEcho.Echo;
    }

    #endregion
}
