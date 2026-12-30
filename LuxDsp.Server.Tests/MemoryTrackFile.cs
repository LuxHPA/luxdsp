// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;

namespace LuxDsp.Server.Tests;

/// <summary>
/// A track file in memory that records the offsets it is opened at
/// </summary>
/// <param name="content">The bytes of the file</param>
/// <param name="honoursOffsets">Whether it opens at the offset asked for, otherwise always at its first byte</param>
internal sealed class MemoryTrackFile(byte[] content, bool honoursOffsets) : ITrackFile
{
    #region Public methods

    /// <inheritdoc/>
    public Task<TrackFileStream> OpenAsync(long offset, CancellationToken cancellation)
    {
        this.Offsets.Add(offset);
        long from = honoursOffsets ? offset : 0;
        int at = (int)Math.Min(from, content.Length);
        MemoryStream audio = new MemoryStream(content, at, content.Length - at, false);
        return Task.FromResult(new TrackFileStream(audio, from, content.Length));
    }

    #endregion

    #region Properties

    /// <summary>
    /// The offsets asked for, one per opening
    /// </summary>
    public List<long> Offsets { get; } = new List<long>();

    #endregion
}
