// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Queue.Tests;

/// <summary>
/// The control of a music server whose items are the letters of their tracks: <c>ABC</c> has three tracks of 100 s
/// </summary>
internal sealed class LetterControl : QueueControl
{
    #region Protected methods

    /// <inheritdoc/>
    protected override async Task<IReadOnlyList<QueueTrack>> GetQueueTracksAsync(
        string itemRef, CancellationToken cancellationToken)
    {
        await this.Answer(itemRef);
        return itemRef.Select(letter => new QueueTrack(
            new Track(letter.ToString(), letter.ToString(), $"artist {letter}", null, 100, null, null, null, false),
            new LetterFile(letter),
            SourceFormat.Encoded)).ToList();
    }

    #endregion

    #region Properties

    /// <summary>
    /// Completes when the music server answers for an item
    /// </summary>
    public Func<string, Task> Answer { get; set; } = _ => Task.CompletedTask;

    #endregion
}

/// <summary>
/// The file of a track, which no test opens
/// </summary>
/// <param name="Letter">The letter of the track</param>
internal sealed record LetterFile(char Letter) : ITrackFile
{
    #region Public methods

    /// <inheritdoc/>
    public Task<TrackFileStream> OpenAsync(long offset, CancellationToken cancellation) =>
        throw new NotSupportedException();

    #endregion
}
