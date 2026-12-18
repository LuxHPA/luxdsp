// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The volume curves of LMS
/// </summary>
public static class LmsVolume
{
    /// <summary>
    /// The curve of an LMS player of device id 12 (SqueezePlay), the one SlimProto announces, as
    /// <c>Slim::Player::Squeezebox2::volume</c> computes it: <c>getVolume</c> with the parameters of
    /// <c>Slim::Player::SqueezePlay::getVolumeParameters</c>, a range of −74 dB whose lower 25 volumes cover its lower
    /// half, two linear segments that meet at volume 25. Volume 0 is silence.
    /// </summary>
    public static VolumeCurve SqueezePlay { get; } = VolumeCurve.FromLevels(volume => volume == 0
        ? null
        : volume > 25 ? 37.0 / 75.0 * (volume - 100) : 37.0 / 25.0 * volume - 74.0);
}
