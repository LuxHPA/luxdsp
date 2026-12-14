using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Control;
using System.Text.Json;

namespace LuxDsp.Sources.Lms.Tests;

/// <summary>
/// The control of LMS players against a fake server that answers with the captures of LMS: the players and the state of
/// a followed player
/// </summary>
public sealed class LmsPlayerControlTests : IAsyncLifetime
{
    #region Constants

    /// <summary>
    /// The player Studio of the fixtures
    /// </summary>
    private const string Studio = "02:00:00:00:00:01";

    #endregion

    #region Static fields

    /// <summary>
    /// The longest wait for what a test expects
    /// </summary>
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(10);

    #endregion

    #region Fields

    /// <summary>
    /// The Cometd interface of the fake server
    /// </summary>
    private readonly FakeCometd _cometd = new FakeCometd();

    /// <summary>
    /// The sources of Don't Stop The Music the control keeps
    /// </summary>
    private readonly MemoryRadioSources _radioSources = new MemoryRadioSources();

    /// <summary>
    /// The fake server
    /// </summary>
    private FakeLms _lms = null!;

    /// <summary>
    /// The control under test
    /// </summary>
    private LmsPlayerControl _control = null!;

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the fake server and the control, and waits until the control lists the two players
    /// </summary>
    public async Task InitializeAsync()
    {
        this._lms = await FakeLms.StartAsync(null);
        this._lms.Cometd = this._cometd.HandleAsync;
        this._lms.JsonRpc = async context =>
        {
            using JsonDocument body = await JsonDocument.ParseAsync(context.Request.Body);
            string[] terms = body.RootElement.GetProperty("params")[1].EnumerateArray().Select(term => term.ToString()).ToArray();
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(Answer(terms));
        };
        this._control = new LmsPlayerControl(this._lms.Server, this._radioSources, NullLogger.Instance);
        await UntilAsync(() => this._control.Players.Current.Value.Count == 2);
    }

    /// <summary>
    /// Stops the control, then the fake server
    /// </summary>
    public async Task DisposeAsync()
    {
        await this._control.DisposeAsync();
        await this._lms.DisposeAsync();
    }

    /// <summary>
    /// The players and the state of the connection come from the server status
    /// </summary>
    [Fact]
    public void PlayersAndStateComeFromTheServerStatus()
    {
        Assert.Equal(ControlState.Connected, this._control.State.Current.Value);
        Assert.Equal(
            new PlayerEntry[] { new PlayerEntry("02:00:00:00:00:02", "Cucina", false), new PlayerEntry(Studio, "Studio", true) },
            this._control.Players.Current.Value);
    }

    /// <summary>
    /// A followed player has its state, the three lines of its track, its queue and the time left in it
    /// </summary>
    [Fact]
    public async Task FollowedPlayerHasThreeLinesQueueAndTimeLeft()
    {
        using IDisposable follow = this._control.Follow(Studio);
        await UntilAsync(() =>
        {
            PlayerSnapshot? current = this._control.Snapshot(Studio);
            return current is not null && current.Queue.RemainingSeconds is not null && current.NowPlaying is not null;
        });

        PlayerSnapshot snapshot = this._control.Snapshot(Studio)!;
        Assert.Equal("Studio", snapshot.Player.Name);
        Assert.Equal(PlayState.Loading, snapshot.Player.State);
        Assert.True(snapshot.Player.Shuffle);
        Assert.Equal(RepeatMode.All, snapshot.Player.Repeat);
        Assert.Equal(VolumeKind.Absolute, snapshot.Player.Volume.Kind);
        Assert.Equal(LmsVolume.SqueezePlay.LevelOf(35), snapshot.Player.Volume.Value);
        Assert.False(snapshot.Player.Volume.Muted);
        Assert.Equal(98, snapshot.Player.Volume.Scale!.Count);
        Assert.Null(snapshot.Player.Volume.Scale[0]);
        Assert.True(snapshot.Player.Commands.HasFlag(PlayerCommands.Seek));
        NowPlaying track = snapshot.NowPlaying!;
        Assert.Equal("Mareggiata", track.Line1);
        Assert.Equal("Città Aperta", track.Line2);
        Assert.Equal("Porto", track.Line3);
        Assert.Equal(24.5, track.Duration);
        Assert.Equal(0, track.Position);
        Assert.NotNull(track.ImageKey);
        Assert.Equal("track_id:5", track.Ref);
        Assert.Equal("album_id:3", track.AlbumRef);
        Assert.Equal("artist_id:4", track.ArtistRef);
        Assert.False(track.StartsRadio);
        Assert.Equal(3, snapshot.Queue.Count);
        Assert.Equal(1, snapshot.Queue.CurrentIndex);
        Assert.Equal(30.1 + 24.5, snapshot.Queue.RemainingSeconds!.Value, 6);

        QueuePage page = await this._control.GetQueueAsync(Studio, 1, 5, CancellationToken.None);
        Assert.Equal(snapshot.Queue.Version, page.Version);
        Assert.Equal(3, page.Count);
        Assert.Equal(new string[] { "1", "2" }, page.Items.Select(item => item.Id));
        Assert.Equal(new string[] { "Mareggiata", "Notturno" }, page.Items.Select(item => item.Line1));
        Assert.Equal(
            new ItemRefs[] { new ItemRefs("track_id:5", "album_id:3", "artist_id:4"), new ItemRefs("track_id:6", "album_id:4", "artist_id:6") },
            page.Items.Select(item => new ItemRefs(item.Ref, item.AlbumRef, item.ArtistRef)));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The answer of the fake server to a request: the captured status for a status, an empty result otherwise
    /// </summary>
    /// <param name="terms">The terms of the request</param>
    /// <returns>The answer as JSON</returns>
    private static string Answer(string[] terms)
    {
        if (terms.Length > 0 && terms[0] == "status")
            return Fixture.Text("JsonRpc/status.json");
        return @"{""result"":{}}";
    }

    /// <summary>
    /// Waits until <paramref name="condition"/> holds, failing after <see cref="s_patience"/>
    /// </summary>
    /// <param name="condition">The condition, checked every 20 ms</param>
    private static async Task UntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new CancellationTokenSource(s_patience);
        while (!condition())
            await Task.Delay(20, timeout.Token);
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// The references of a queue item
    /// </summary>
    /// <param name="Ref">The reference of the track</param>
    /// <param name="AlbumRef">The reference of its album</param>
    /// <param name="ArtistRef">The reference of its artist</param>
    private sealed record ItemRefs(string? Ref, string? AlbumRef, string? ArtistRef);

    #endregion
}
