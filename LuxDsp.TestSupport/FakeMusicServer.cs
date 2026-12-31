// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources;
using Microsoft.AspNetCore.Http;
using System.Collections.Concurrent;
using System.Globalization;

namespace LuxDsp.TestSupport;

/// <summary>
/// An in-process music server with a source of it under test, for the servers whose queues LuxDSP keeps
/// </summary>
internal abstract class FakeMusicServer : IAsyncDisposable
{
    #region Fields

    /// <summary>
    /// The web server that answers
    /// </summary>
    private LoopbackServer _web = null!;

    /// <summary>
    /// The source under test
    /// </summary>
    private IControlSource _source = null!;

    /// <summary>
    /// The request of the last track an engine was told to start
    /// </summary>
    private TrackRequest _started = null!;

    #endregion

    #region Public methods

    /// <summary>
    /// Waits until the control is connected
    /// </summary>
    public Task WaitAsync() => UntilAsync(() => this.Control.State.Current.Value == ControlState.Connected);

    /// <summary>
    /// Waits until something is so
    /// </summary>
    /// <param name="holds">Whether it is so</param>
    public static async Task UntilAsync(Func<bool> holds)
    {
        using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!holds())
            await Task.Delay(5, limit.Token);
    }

    /// <summary>
    /// The items of a page of a list
    /// </summary>
    /// <param name="total">The items of the list</param>
    /// <param name="offset">The index of the first item, as in the request</param>
    /// <param name="count">Most items, as in the request</param>
    /// <param name="item">The JSON of the item of an index</param>
    /// <returns>The items, separated by commas</returns>
    public static string Page(int total, string? offset, string? count, Func<int, string> item)
    {
        int first = int.Parse(offset!, CultureInfo.InvariantCulture);
        int most = int.Parse(count!, CultureInfo.InvariantCulture);
        return string.Join(',', Enumerable.Range(0, total).Skip(first).Take(most).Select(item));
    }

    /// <summary>
    /// Connects a player
    /// </summary>
    /// <returns>Its session</returns>
    public Task<Session> ConnectAsync() =>
        this._source.Attach(new PlayerIdentity("p", "Player", new MacAddress(new byte[6]), true))
            .ConnectAsync(CancellationToken.None);

    /// <summary>
    /// Plays an item on a player
    /// </summary>
    /// <param name="play">The item</param>
    /// <returns>The session of the player, with the file its engine is told to start</returns>
    public async Task<(Session Session, ITrackFile File)> PlayAsync(ItemPlay play)
    {
        Session session = await this.ConnectAsync();
        await this.Control.PlayAsync("p", play, CancellationToken.None);
        SessionCommand? command;
        do
            command = await session.Commands.NextAsync(CancellationToken.None);
        while (command is not SessionCommand.Start);

        this._started = ((SessionCommand.Start)command).Track;
        return (session, Assert.IsType<FileOrigin>(this._started.Origin).File);
    }

    /// <summary>
    /// Has an engine ask for the file of a track, which this server answers without audio
    /// </summary>
    /// <param name="trackRef">The reference of the track</param>
    public async Task AskFileAsync(string trackRef)
    {
        ITrackFile file = (await this.PlayAsync(new ItemPlay(trackRef, ItemAction.PlayNow))).File;
        await Assert.ThrowsAsync<InvalidDataException>(() => file.OpenAsync(0, CancellationToken.None));
    }

    /// <summary>
    /// Plays an item on a player whose engine then hears its first track
    /// </summary>
    /// <param name="play">The item</param>
    /// <param name="seconds">The seconds heard at each report of the engine</param>
    /// <returns>The session of the player</returns>
    public async Task<Session> HearAsync(ItemPlay play, params uint[] seconds)
    {
        Session session = (await this.PlayAsync(play)).Session;
        session.Reports.Send(new SessionEvent(SessionEventKind.Started, this._started), new PlaybackReport());
        this.Heard(session, seconds);
        return session;
    }

    /// <summary>
    /// The engine of a player goes on with its track
    /// </summary>
    /// <param name="session">The session of the player</param>
    /// <param name="seconds">The seconds heard at each report of the engine</param>
    public void Heard(Session session, params uint[] seconds)
    {
        foreach (uint heard in seconds)
        {
            session.Reports.Send(
                new SessionEvent(SessionEventKind.Status, this._started),
                new PlaybackReport { HeardMs = heard * 1000, ElapsedMs = heard * 1000 });
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await this._source.DisposeAsync();
        await this._web.DisposeAsync();
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// Starts the server and a source of it
    /// </summary>
    /// <param name="start">Starts the source from the address of the server</param>
    protected async Task StartAsync(Func<Uri, ISource> start)
    {
        this._web = await LoopbackServer.StartAsync(this.AnswerAsync);
        this._source = (IControlSource)start(this._web.Address);
    }

    /// <summary>
    /// Answers a request
    /// </summary>
    /// <param name="context">The request</param>
    protected abstract Task AnswerAsync(HttpContext context);

    #endregion

    #region Properties

    /// <summary>
    /// The control under test
    /// </summary>
    public IPlayerControl Control => this._source.Control!;

    #endregion
}

/// <summary>
/// A request a music server took
/// </summary>
/// <param name="Path">What it asks for</param>
internal abstract record ServerRequest(string Path);

/// <summary>
/// A <see cref="FakeMusicServer"/> that keeps the requests it takes: each test sets the answers it needs
/// </summary>
/// <typeparam name="TRequest">The requests</typeparam>
internal abstract class FakeMusicServer<TRequest> : FakeMusicServer where TRequest : ServerRequest
{
    #region Public methods

    /// <summary>
    /// The requests of a path so far
    /// </summary>
    /// <param name="path">The path</param>
    /// <returns>The requests, in order</returns>
    public IReadOnlyList<TRequest> Of(string path) => [.. this.Requests.Where(request => request.Path == path)];

    /// <summary>
    /// Whether requests go on once those of a session that failed are over: the next session begins after a second
    /// </summary>
    public async Task<bool> IsAskedAgainAsync()
    {
        this.Requests.Clear();
        await Task.Delay(TimeSpan.FromSeconds(2));
        return !this.Requests.IsEmpty;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The requests taken, in order
    /// </summary>
    public ConcurrentQueue<TRequest> Requests { get; } = new ConcurrentQueue<TRequest>();

    /// <summary>
    /// What each path answers with; a path without one answers that it is done
    /// </summary>
    public ConcurrentDictionary<string, Func<TRequest, string>> Answers { get; } =
        new ConcurrentDictionary<string, Func<TRequest, string>>();

    #endregion
}
