// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources;

/// <summary>
/// The file of a track on a music server that can send it from any byte
/// </summary>
public interface ITrackFile
{
    /// <summary>
    /// Opens the file at <paramref name="offset"/>, or before it when the server ignores the offset. An offset at or
    /// past the end of the file gives an empty stream that begins there.
    /// </summary>
    /// <param name="offset">The byte to start from</param>
    /// <param name="cancellation">Abandons the opening</param>
    /// <returns>The open file, which the caller disposes</returns>
    Task<TrackFileStream> OpenAsync(long offset, CancellationToken cancellation);
}

/// <summary>
/// The file of a track, open at a byte
/// </summary>
/// <param name="Audio">The bytes, up to the end of the file</param>
/// <param name="Offset">
/// The byte of the file <paramref name="Audio"/> begins at: 0 when the server ignored the offset
/// </param>
/// <param name="Length">The bytes of the whole file, when the server tells</param>
public sealed record TrackFileStream(Stream Audio, long Offset, long? Length);
