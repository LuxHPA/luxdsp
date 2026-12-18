// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Roon;

/// <summary>
/// The volume curves of Roon
/// </summary>
public static class RoonVolume
{
    /// <summary>
    /// The curve of the device volume of a Squeezebox in Roon: volume <c>v</c> is <c>50/101 × (v − 100)</c> dB, so
    /// volume 100 is unity gain and volume 0 is −49.5 dB, never silence
    /// </summary>
    public static VolumeCurve Squeezebox { get; } = VolumeCurve.FromLevels(volume => 50.0 / 101.0 * (volume - VolumeCurve.MaxVolume));
}
