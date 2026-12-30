// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Threading.Channels;

namespace LuxDsp.Sources.Queue.Tests;

/// <summary>
/// The control of a music server whose items are the letters of their tracks: <c>ABC</c> has three tracks of 100 s
/// </summary>
internal sealed class LetterControl : QueueControl
{
    #region Fields

    /// <summary>
    /// The listenings told
    /// </summary>
    private readonly Channel<Listening> _told = Channel.CreateUnbounded<Listening>();

    #endregion

    #region Public methods

    /// <summary>
    /// Takes the listenings told so far
    /// </summary>
    /// <param name="count">How many they are</param>
    /// <returns>
    /// The listenings in order, with a space between them: the letter of the track, the first letter of the stage and
    /// the seconds heard
    /// </returns>
    public async Task<string> ToldAsync(int count)
    {
        using CancellationTokenSource stop = new CancellationTokenSource();
        Task reports = this.ReportListeningAsync(stop.Token);
        List<string> told = new List<string>();
        while (told.Count < count)
        {
            Listening listening = await this._told.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            told.Add($"{listening.Track.Ref}{listening.Stage.ToString()[0]}{listening.Listened}");
        }
        await stop.CancelAsync();
        await reports;
        Assert.False(this._told.Reader.TryRead(out _));
        return string.Join(' ', told);
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async Task<IReadOnlyList<QueueTrack>> GetQueueTracksAsync(
        string itemRef, CancellationToken cancellationToken)
    {
        await this.Answer(itemRef);
        return itemRef.Select(letter => new QueueTrack(
            new Track(letter.ToString(), letter.ToString(), $"artist {letter}", null, 100, null, null, null, false),
            new LetterFile(letter),
            SourceFormat.Encoded,
            false)).ToList();
    }

    /// <inheritdoc/>
    protected override Task SetFavoriteAsync(string trackRef, bool favorite, CancellationToken cancellationToken) =>
        this.Answer(trackRef);

    /// <inheritdoc/>
    protected override Task SaveQueueAsync(
        string name, IReadOnlyList<Track> tracks, CancellationToken cancellationToken) =>
        this.Answer(name + string.Concat(tracks.Select(track => track.Ref)));

    /// <inheritdoc/>
    protected override Task ReportAsync(Listening listening, CancellationToken cancellationToken) =>
        this._told.Writer.WriteAsync(listening, cancellationToken).AsTask();

    #endregion

    #region Properties

    /// <summary>
    /// Completes when the music server answers for an item, a favorite or a queue to save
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
