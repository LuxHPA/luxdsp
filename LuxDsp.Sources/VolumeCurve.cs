// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol;

namespace LuxDsp.Sources;

/// <summary>
/// The volume curve of a music server: the Q16.16 gain it sends in <c>audg</c> for each of its volumes 0 to 100. The
/// neutral volume of the players is the volume of the music server they are connected to, so the curve is the only
/// place where a volume becomes a gain or a level in dB, both ways. A level from −30 to 0 dB takes a multiple of 256 as
/// gain, a lower one the nearest Q16.16 gain, as <c>dBToFixed</c> of LMS computes it. Neighbouring volumes that share a
/// gain share a level, so the scale lists each gain once, with the highest volume that has it, the one
/// <see cref="VolumeForGain"/> picks: every level of the scale goes back to a volume of the same gain.
/// </summary>
public sealed class VolumeCurve
{
    #region Constants

    /// <summary>
    /// The highest volume
    /// </summary>
    public const int MaxVolume = ProtocolLimits.MaxVolume;

    #endregion

    #region Fields

    /// <summary>
    /// The gain of each volume, from volume 0 to 100
    /// </summary>
    private readonly int[] _gains;

    #endregion

    #region Constructor

    /// <summary>
    /// The curve whose volume <c>v</c> is the level <paramref name="levelOf"/> gives for it
    /// </summary>
    /// <param name="levelOf">The level in dB of each volume, at most 0; <see langword="null"/> is silence</param>
    private VolumeCurve(Func<int, double?> levelOf)
    {
        List<double?> levels = new List<double?>();

        this._gains = new int[MaxVolume + 1];
        for (int volume = 0; volume <= MaxVolume; volume++)
        {
            double? level = levelOf(volume);
            if (level is null)
                continue;

            double multiplier = Math.Pow(10.0, level.Value / 20.0);
            this._gains[volume] = level.Value >= -30.0
                ? (int)(multiplier * 256.0 + 0.5) * 256
                : (int)(multiplier * ProtocolLimits.UnityGainQ16_16 + 0.5);
        }

        // Each gain once, with the highest volume that has it
        for (int volume = 0; volume <= MaxVolume; volume++)
        {
            if (volume == MaxVolume || this._gains[volume] != this._gains[volume + 1])
                levels.Add(this.LevelOf(volume));
        }

        this.Levels = levels.AsReadOnly();
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The curve whose volume <c>v</c> is the level <paramref name="levelOf"/> gives for it
    /// </summary>
    /// <param name="levelOf">The level in dB of each volume 0 to 100, at most 0; <see langword="null"/> is silence</param>
    /// <returns>The curve</returns>
    public static VolumeCurve FromLevels(Func<int, double?> levelOf) => new VolumeCurve(levelOf);

    /// <summary>
    /// The Q16.16 gain the music server sends for a volume
    /// </summary>
    /// <param name="volume">The volume; outside 0 to 100, the nearest of the two</param>
    /// <returns>The gain</returns>
    public int GainForVolume(int volume) => this._gains[Math.Clamp(volume, 0, MaxVolume)];

    /// <summary>
    /// The volume whose gain is the closest to <paramref name="gainQ16_16"/> without exceeding it, the highest such
    /// volume when several share that gain: writing it never sets a higher level than <paramref name="gainQ16_16"/>.
    /// A gain below that of every volume is volume 0.
    /// </summary>
    /// <param name="gainQ16_16">The Q16.16 gain</param>
    /// <returns>The volume, 0 to 100</returns>
    public int VolumeForGain(int gainQ16_16)
    {
        // The gains of LMS do not grow everywhere with the volume (volume 39 is 2050, volume 40 is 2048): only a gain
        // at least as high as the best so far replaces it, so the last such volume is the closest and the highest of
        // equals
        int best = 0;
        int bestGain = int.MinValue;
        for (int volume = 0; volume <= MaxVolume; volume++)
        {
            int gain = this._gains[volume];
            if (gain <= gainQ16_16 && gain >= bestGain)
            {
                best = volume;
                bestGain = gain;
            }
        }

        return best;
    }

    /// <summary>
    /// The level in dB of a volume
    /// </summary>
    /// <param name="volume">The volume; outside 0 to 100, the nearest of the two</param>
    /// <returns>The level; <see langword="null"/> for a gain of 0, silence</returns>
    public double? LevelOf(int volume)
    {
        int gain = this.GainForVolume(volume);
        return gain == 0 ? null : 20 * Math.Log10((double)gain / ProtocolLimits.UnityGainQ16_16);
    }

    /// <summary>
    /// The volume whose gain is the closest to <paramref name="level"/> without exceeding it
    /// </summary>
    /// <param name="level">The level in dB; <see langword="null"/>, silence, is volume 0</param>
    /// <returns>The volume, 0 to 100</returns>
    public int VolumeOf(double? level) => this.VolumeForGain(level.HasValue
        ? (int)Math.Min(Math.Round(ProtocolLimits.UnityGainQ16_16 * Math.Pow(10, level.Value / 20)), ProtocolLimits.UnityGainQ16_16)
        : 0);

    /// <summary>
    /// The volume the music server takes for a neutral volume a player reported, and its gain: the neutral volume is
    /// the volume of the music server as it is
    /// </summary>
    /// <param name="neutralVolume">The neutral volume the player reported, 0 to 100</param>
    /// <returns>The volume and its gain</returns>
    public SourceVolume Adopt(int neutralVolume) => new SourceVolume(neutralVolume, this.GainForVolume(neutralVolume));

    #endregion

    #region Properties

    /// <summary>
    /// The levels of the volumes in dB, from volume 0 to 100, each gain once; <see langword="null"/> is silence
    /// </summary>
    public IReadOnlyList<double?> Levels { get; }

    #endregion
}

/// <summary>
/// A volume of the source: its volume on its curve, which is the neutral volume of the players, and the Q16.16 gain
/// that goes with it
/// </summary>
/// <param name="NeutralVolume">The volume, 0 to 100</param>
/// <param name="GainQ16_16">The gain</param>
public readonly record struct SourceVolume(int NeutralVolume, int GainQ16_16);
