// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Queue.Tests;

/// <summary>
/// The names of the formats
/// </summary>
public sealed class TrackFormatTests
{
    #region Public methods

    /// <summary>
    /// PCM takes the name of its file, which is one for the extensions of the same kind of file
    /// </summary>
    /// <param name="path">The path of the file</param>
    /// <param name="codec">The name</param>
    [Theory]
    [InlineData("/music/a.aif", "AIFF")]
    [InlineData("/music/a.aiff", "AIFF")]
    [InlineData("/music/a.wav", "WAV")]
    public void PcmTakesTheNameOfItsFile(string path, string codec) =>
        Assert.Equal(new TrackFormat(codec, 44100, 16), TrackFormat.FromFfmpeg("pcm_s16be", path, 44100, 16));

    #endregion
}
