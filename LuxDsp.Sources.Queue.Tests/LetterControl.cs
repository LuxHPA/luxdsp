// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Threading.Channels;

namespace LuxDsp.Sources.Queue.Tests;

/// <summary>
/// The control of a music server whose items are the letters of their tracks: <c>ABC</c> has three tracks of 100 s
/// </summary>
/// <param name="log">The log</param>
internal sealed class LetterControl(MemoryLogger<LetterControl> log) : MusicServerControl("Letters", log)
{
    #region Fields

    /// <summary>
    /// The listenings told
    /// </summary>
    private readonly Channel<Listening> _told = Channel.CreateUnbounded<Listening>();

    /// <summary>
    /// The session of <see cref="Open"/>
    /// </summary>
    private Func<CancellationToken, Task> _session = null!;

    #endregion

    #region Public methods

    /// <summary>
    /// Connects to the music server
    /// </summary>
    /// <param name="session">Runs a session</param>
    public void Open(Func<CancellationToken, Task> session)
    {
        this._session = session;
        this.Start();
    }

    /// <inheritdoc/>
    public override Task<ControlImage> GetImageAsync(string key, int pixels, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    /// <summary>
    /// Takes the listenings told so far
    /// </summary>
    /// <param name="count">How many they are</param>
    /// <returns>
    /// The listenings in order, with a space between them: the letter of the track, the first letter of the stage, or
    /// <c>=</c> for a pause, and the seconds heard
    /// </returns>
    public async Task<string> ToldAsync(int count)
    {
        using CancellationTokenSource stop = new CancellationTokenSource();
        Task reports = this.ReportListeningAsync(stop.Token);
        List<string> told = new List<string>();
        while (told.Count < count)
        {
            Listening listening = await this._told.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            char stage = listening.Stage == ListeningStage.Paused ? '=' : listening.Stage.ToString()[0];
            told.Add($"{listening.Track.Ref}{stage}{listening.Listened}");
            this.Listenings.Add(listening.StartedAt);
        }
        await stop.CancelAsync();
        await reports;
        Assert.False(this._told.Reader.TryRead(out _));
        return string.Join(' ', told);
    }

    /// <inheritdoc cref="MusicServerControl.ReadFavoriteAsync"/>
    public new Task ReadFavoriteAsync(string trackRef, Func<Task<bool>> read) =>
        base.ReadFavoriteAsync(trackRef, read);

    /// <inheritdoc cref="MusicServerControl.ReportAsync"/>
    public new Task ReportAsync(Listening listening, CancellationToken cancellationToken) =>
        base.ReportAsync(listening, cancellationToken);

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override void Release() => this.Released = true;

    /// <inheritdoc/>
    protected override Task SessionAsync(CancellationToken cancellationToken) => this._session(cancellationToken);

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
    protected override async Task TellAsync(Listening listening, CancellationToken cancellationToken)
    {
        await this.Answer(listening.Track.Ref);
        await this._told.Writer.WriteAsync(listening, cancellationToken);
    }

    #endregion

    #region Properties

    /// <summary>
    /// Completes when the music server answers for an item, a favorite, a queue to save or a listening
    /// </summary>
    public Func<string, Task> Answer { get; set; } = _ => Task.CompletedTask;

    /// <summary>
    /// When the listening of each stage taken by <see cref="ToldAsync"/> began
    /// </summary>
    public List<DateTimeOffset> Listenings { get; } = new List<DateTimeOffset>();

    /// <summary>
    /// Whether the clients of the music server are released
    /// </summary>
    public bool Released { get; private set; }

    /// <inheritdoc/>
    public override ControlCapabilities Capabilities => throw new NotSupportedException();

    /// <inheritdoc/>
    protected override IServerLibrary Library => throw new NotSupportedException();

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
