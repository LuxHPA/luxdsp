// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using static LuxDsp.Sources.SessionEventKind;

namespace LuxDsp.Sources.Queue.Tests;

/// <summary>
/// The queue of a player, from the commands of the clients to those of the engine and back
/// </summary>
public sealed class QueueControlTests
{
    #region Static fields

    /// <summary>
    /// The player of the tests
    /// </summary>
    private static readonly PlayerIdentity s_player =
        new PlayerIdentity("p", "Player", new MacAddress(new byte[6]), true);

    #endregion

    #region Fields

    /// <summary>
    /// The log of the control
    /// </summary>
    private readonly MemoryLogger<LetterControl> _log = new MemoryLogger<LetterControl>();

    /// <summary>
    /// The control under test
    /// </summary>
    private readonly LetterControl _control;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the control
    /// </summary>
    public QueueControlTests()
    {
        this._control = new LetterControl(this._log);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The next track goes to the engine once the current one is read, and becomes the current one once it is heard
    /// </summary>
    [Fact]
    public async Task TheNextTrackIsReadyBeforeTheCurrentOneEnds()
    {
        FakeEngine engine = await this.PlayAsync("AB");
        Assert.Equal("", await engine.TakeAsync());
        engine.Report('A', SourceComplete);
        Assert.Equal("B", await engine.TakeAsync());
        engine.Heard('A', 99, 99);
        Assert.Equal("A*B", this.Shown());
        engine.Report('B', Started);
        Assert.Equal("AB*", this.Shown());
        engine.Report('B', SourceComplete, TrackEnded);
        Assert.Equal("", await engine.TakeAsync());
        Assert.Equal((PlayState.Stopped, "AB*"), (this.Snapshot().Player.State, this.Shown()));
        await this.SendAsync(new PlayerCommand.Play());
        Assert.Equal("B", await engine.TakeAsync());
    }

    /// <summary>
    /// The repeat turned on once the last track is read sends the track that follows; a track already sent still plays
    /// </summary>
    /// <param name="repeat">The repeat mode</param>
    /// <param name="sent">The track sent</param>
    [Theory]
    [InlineData(RepeatMode.All, "A")]
    [InlineData(RepeatMode.One, "B")]
    public async Task ARepeatTurnedOnAtTheEndGoesOn(RepeatMode repeat, string sent)
    {
        FakeEngine engine = await this.PlayAsync("AB");
        engine.Report('A', SourceComplete);
        Assert.Equal("B", await engine.TakeAsync());
        engine.Report('B', Started, SourceComplete);
        await this.SendAsync(new PlayerCommand.SetRepeat(repeat));
        Assert.Equal(sent, await engine.TakeAsync());
        await this.SendAsync(new PlayerCommand.SetRepeat(RepeatMode.Off));
        Assert.Equal("", await engine.TakeAsync());
    }

    /// <summary>
    /// A next track short enough to be read before it is heard is followed by its next one once it is heard
    /// </summary>
    [Fact]
    public async Task AShortTrackIsFollowedOnceHeard()
    {
        FakeEngine engine = await this.PlayAsync("ABC");
        engine.Report('A', SourceComplete);
        await engine.TakeAsync();
        engine.Report('B', SourceComplete);
        Assert.Equal("", await engine.TakeAsync());
        engine.Report('B', Started);
        Assert.Equal("C", await engine.TakeAsync());
    }

    /// <summary>
    /// The reports of a track that a jump ended do not count for the one that follows it
    /// </summary>
    [Fact]
    public async Task ReportsOfAnEndedTrackAreIgnored()
    {
        FakeEngine engine = await this.PlayAsync("ABC");
        await this.SendAsync(new PlayerCommand.Next());
        engine.Report('A', SourceComplete, TrackEnded);
        Assert.Equal("stop B", await engine.TakeAsync());
        Assert.Equal((PlayState.Loading, "AB*C"), (this.Snapshot().Player.State, this.Shown()));
        engine.Report('B', Started);
        Assert.Equal(PlayState.Playing, this.Snapshot().Player.State);
    }

    /// <summary>
    /// A track that fails is skipped and told by its title, and the queue gives up once a whole round failed, repeat
    /// one included
    /// </summary>
    /// <param name="repeat">The repeat mode</param>
    /// <param name="starts">The starts after the first failure</param>
    /// <param name="failed">The failures told, each with its number</param>
    [Theory]
    [InlineData(RepeatMode.Off, "stop B stop C stop", "1A 2B 3C")]
    [InlineData(RepeatMode.All, "stop B stop C stop A stop", "1A 2B 3C 4A")]
    [InlineData(RepeatMode.One, "stop A stop B stop C stop", "1A 2A 3B 4C")]
    public async Task FailingTracksAreSkippedForOneRound(RepeatMode repeat, string starts, string failed)
    {
        FakeEngine engine = await this.PlayAsync("ABC");
        await this.SendAsync(new PlayerCommand.SetRepeat(repeat));
        Assert.Null(this.Snapshot().Failed);
        List<string> taken = new List<string>();
        List<string> told = new List<string>();
        for (int failures = 0; failures < 6 && this.Snapshot().Player.State != PlayState.Stopped; failures++)
        {
            engine.Report(taken.LastOrDefault("A")[^1], Failed);
            taken.Add(await engine.TakeAsync());
            told.Add($"{this.Snapshot().Failed!.Id}{this.Snapshot().Failed!.Title}");
        }
        Assert.Equal(starts, string.Join(' ', taken));
        Assert.Equal(failed, string.Join(' ', told));
        Assert.Equal(PlayState.Stopped, this.Snapshot().Player.State);
    }

    /// <summary>
    /// The failure of the next track, which the engine tells once the current one is played out, skips the next track
    /// and is told by its title; the current one was heard to its end
    /// </summary>
    /// <param name="joined">
    /// Whether the next track had joined the stream of the current one, whose end the engine then tells last
    /// </param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheFailureOfTheNextTrackIsItsOwn(bool joined)
    {
        FakeEngine engine = await this.PlayAsync("ABC");
        engine.Report('A', SourceComplete);
        await engine.TakeAsync();
        if (!joined)
            engine.Report('A', TrackEnded);
        engine.Report('B', Failed);
        if (joined)
            engine.Report('A', TrackEnded);
        Assert.Equal("stop C", await engine.TakeAsync());
        Assert.Equal((1ul, "B"), (this.Snapshot().Failed!.Id, this.Snapshot().Failed!.Title));
        Assert.Equal((PlayState.Loading, "ABC*"), (this.Snapshot().Player.State, this.Shown()));
        Assert.Equal("AS0 AE100", await this._control.ToldAsync(2));
    }

    /// <summary>
    /// A track without audio from the position asked for, as past the end of a file cut short, ends without a start:
    /// the next one is heard as itself, and ends as itself
    /// </summary>
    [Fact]
    public async Task ATrackWithoutAudioGivesWayToTheNext()
    {
        FakeEngine engine = await this.PlayAsync("AB");
        await this.SendAsync(new PlayerCommand.Seek(90));
        Assert.Equal("stop A90", await engine.TakeAsync());
        engine.Report('A', SourceComplete);
        Assert.Equal("B", await engine.TakeAsync());
        engine.Report('B', Started);
        Assert.Equal((PlayState.Playing, "AB*"), (this.Snapshot().Player.State, this.Shown()));
        engine.Report('B', SourceComplete, TrackEnded);
        Assert.Equal((PlayState.Stopped, "AB*"), (this.Snapshot().Player.State, this.Shown()));
    }

    /// <summary>
    /// A next track without audio, whose end is all the engine tells of it, is followed by its next one
    /// </summary>
    [Fact]
    public async Task ANextTrackWithoutAudioIsFollowed()
    {
        FakeEngine engine = await this.PlayAsync("ABC");
        engine.Report('A', SourceComplete);
        Assert.Equal("B", await engine.TakeAsync());
        engine.Report('B', SourceComplete, TrackEnded);
        Assert.Equal("C", await engine.TakeAsync());
        Assert.Equal((PlayState.Loading, "ABC*"), (this.Snapshot().Player.State, this.Shown()));
        engine.Report('C', Started);
        Assert.Equal(PlayState.Playing, this.Snapshot().Player.State);
    }

    /// <summary>
    /// A pause that finds the current track ended, before the next one starts apart, holds the queue at the start of
    /// the next one
    /// </summary>
    [Fact]
    public async Task APauseBetweenTwoTracksHoldsTheNext()
    {
        FakeEngine engine = await this.PlayAsync("AB");
        engine.Report('A', SourceComplete);
        Assert.Equal("B", await engine.TakeAsync());
        await this.SendAsync(new PlayerCommand.Pause());
        engine.Report('A', TrackEnded);
        Assert.Equal("pause status stop", await engine.TakeAsync());
        engine.Report('B', Started);
        Assert.Equal((PlayState.Paused, "AB*"), (this.Snapshot().Player.State, this.Shown()));
        Assert.Equal(0, this.Snapshot().NowPlaying!.Position);
        await this.SendAsync(new PlayerCommand.Play());
        Assert.Equal("B", await engine.TakeAsync());
    }

    /// <summary>
    /// A seek starts the track again from the position, from which the time counts; in pause it waits for play, and
    /// past the end it goes to the next track
    /// </summary>
    [Fact]
    public async Task ASeekStartsTheTrackFromThePosition()
    {
        FakeEngine engine = await this.PlayAsync("AB");
        await this.SendAsync(new PlayerCommand.Seek(40));
        Assert.Equal("stop A40", await engine.TakeAsync());
        engine.Report('A', Started);
        engine.Heard('A', 5, 5);
        Assert.InRange(this.Snapshot().NowPlaying!.Position!.Value, 45, 46);

        await this.SendAsync(new PlayerCommand.Pause());
        await this.SendAsync(new PlayerCommand.Play());
        Assert.Equal("pause status resume", await engine.TakeAsync());
        await this.SendAsync(new PlayerCommand.Pause());
        await this.SendAsync(new PlayerCommand.Seek(20));
        Assert.Equal("pause status stop", await engine.TakeAsync());
        Assert.Equal(20, this.Snapshot().NowPlaying!.Position);
        await this.SendAsync(new PlayerCommand.Play());
        Assert.Equal("A20", await engine.TakeAsync());
        await this.SendAsync(new PlayerCommand.Seek(101));
        Assert.Equal("stop B", await engine.TakeAsync());
    }

    /// <summary>
    /// A seek to the end of a track or past it goes on as when the track ends by itself: with the next one, or, after
    /// the last one, as the repeat says; from a pause, once it plays
    /// </summary>
    /// <param name="item">The queue, whose first track plays</param>
    /// <param name="repeat">The repeat mode</param>
    /// <param name="seconds">The position asked for, of the 100 seconds of the track</param>
    /// <param name="paused">Whether the player is paused, and plays after the seek</param>
    /// <param name="sent">The commands it sends</param>
    /// <param name="state">What the player does then</param>
    [Theory]
    [InlineData("AB", RepeatMode.Off, 100, false, "stop B", PlayState.Loading)]
    [InlineData("AB", RepeatMode.One, 100, false, "stop A", PlayState.Loading)]
    [InlineData("A", RepeatMode.All, 100, false, "stop A", PlayState.Loading)]
    [InlineData("A", RepeatMode.Off, 100, false, "stop", PlayState.Stopped)]
    [InlineData("A", RepeatMode.Off, 101, false, "stop", PlayState.Stopped)]
    [InlineData("A", RepeatMode.Off, 100, true, "pause status stop", PlayState.Stopped)]
    [InlineData("AB", RepeatMode.Off, 100, true, "pause status stop B", PlayState.Loading)]
    public async Task ASeekToTheEndEndsTheTrack(
        string item, RepeatMode repeat, double seconds, bool paused, string sent, PlayState state)
    {
        FakeEngine engine = await this.PlayAsync(item);
        await this.SendAsync(new PlayerCommand.SetRepeat(repeat));
        if (paused)
            await this.SendAsync(new PlayerCommand.Pause());
        await this.SendAsync(new PlayerCommand.Seek(seconds));
        if (paused)
        {
            Assert.Equal(PlayState.Paused, this.Snapshot().Player.State);
            await this.SendAsync(new PlayerCommand.Play());
        }
        Assert.Equal(sent, await engine.TakeAsync());
        Assert.Equal((state, 0), (this.Snapshot().Player.State, this.Snapshot().NowPlaying!.Position));
    }

    /// <summary>
    /// A track not heard yet, whose server may be away, leaves the engine in pause and starts again on play
    /// </summary>
    [Fact]
    public async Task ATrackThatLoadsCanBePaused()
    {
        FakeEngine engine = await this.PlayAsync("AB");
        await this.SendAsync(new PlayerCommand.Seek(40));
        await this.SendAsync(new PlayerCommand.Pause());
        Assert.Equal("stop A40 stop", await engine.TakeAsync());
        Assert.Equal((PlayState.Paused, 40), (this.Snapshot().Player.State, this.Snapshot().NowPlaying!.Position));
        await this.SendAsync(new PlayerCommand.Play());
        Assert.Equal("A40", await engine.TakeAsync());
    }

    /// <summary>
    /// Previous and next go around the ends of the queue; on the only track, previous starts it again, and next with
    /// repeat one too
    /// </summary>
    [Fact]
    public async Task PreviousAndNextGoAround()
    {
        FakeEngine engine = await this.PlayAsync("ABC");
        await this.SendAsync(new PlayerCommand.Previous());
        Assert.Equal("stop C", await engine.TakeAsync());
        await this.SendAsync(new PlayerCommand.Next());
        Assert.Equal("stop A", await engine.TakeAsync());
        await this.SendAsync(new PlayerCommand.SetRepeat(RepeatMode.One));
        await this.SendAsync(new PlayerCommand.Next());
        Assert.Equal("stop A", await engine.TakeAsync());
        await this.LoadAsync("D");
        await this.SendAsync(new PlayerCommand.Previous());
        Assert.Equal("stop D stop D", await engine.TakeAsync());
    }

    /// <summary>
    /// A play from a track loads the whole item; the last play asked for wins over one whose tracks come later
    /// </summary>
    [Fact]
    public async Task TheLastPlayWins()
    {
        FakeEngine engine = await this.PlayAsync("A");
        TaskCompletionSource slow = new TaskCompletionSource();
        this._control.Answer = item => item == "BC" ? slow.Task : Task.CompletedTask;
        Task first = this._control.PlayAsync("p", new ItemPlay("BC", ItemAction.PlayNow), CancellationToken.None);
        Task last = this._control.PlayAsync("p", new ItemPlay("DEF", ItemAction.PlayNow, 1), CancellationToken.None);
        slow.SetResult();
        await Task.WhenAll(first, last);
        Assert.Equal("DE*F", this.Shown());
        Assert.EndsWith(" E", await engine.TakeAsync());
    }

    /// <summary>
    /// A change of the track that follows withdraws the one the engine has ready and sends the new one; a change of
    /// anything else leaves the engine alone
    /// </summary>
    /// <param name="edit">The change</param>
    /// <param name="sent">The commands it sends</param>
    /// <param name="shown">The queue after it</param>
    [Theory]
    [InlineData("remove 1", "flush C", "A*CD")]
    [InlineData("remove 2", "", "A*BD")]
    [InlineData("remove 0", "stop B", "B*CD")]
    [InlineData("move 3 1", "flush D", "A*DBC")]
    [InlineData("move 0 2", "flush D", "BCA*D")]
    [InlineData("move 2 3", "", "A*BDC")]
    [InlineData("next E", "flush E", "A*EBCD")]
    [InlineData("add E", "", "A*BCDE")]
    [InlineData("clear", "flush", "A*")]
    public async Task AnEditReplacesOnlyTheTrackThatFollows(string edit, string sent, string shown)
    {
        FakeEngine engine = await this.PlayAsync("ABCD");
        engine.Report('A', SourceComplete);
        Assert.Equal("B", await engine.TakeAsync());
        string version = this.Snapshot().Queue.Version;
        await this.EditAsync(edit);
        Assert.Equal(sent, await engine.TakeAsync());
        Assert.Equal(shown, this.Shown());
        Assert.NotEqual(version, this.Snapshot().Queue.Version);
    }

    /// <summary>
    /// A track added after the last one was read goes to the engine at once
    /// </summary>
    [Fact]
    public async Task ATrackAddedInTheLastSecondsFollows()
    {
        FakeEngine engine = await this.PlayAsync("A");
        engine.Report('A', SourceComplete);
        Assert.Equal("", await engine.TakeAsync());
        await this.EditAsync("add B");
        Assert.Equal("B", await engine.TakeAsync());
    }

    /// <summary>
    /// A withdrawn track the engine goes on to gives way to the one that follows, or to the end of the queue, whether
    /// the track before it joined it or ended apart, and whether the engine tells its start before it takes the
    /// withdrawal or after, having found the player on it
    /// </summary>
    /// <param name="item">The queue, whose second track is removed</param>
    /// <param name="apart">Whether the end of the first track is reported</param>
    /// <param name="taken">Whether the engine takes the withdrawal before it reports the start</param>
    /// <param name="sent">The commands from the removal on</param>
    /// <param name="shown">The queue at the end</param>
    [Theory]
    [InlineData("ABC", false, false, "flush C stop C", "AC*")]
    [InlineData("ABC", true, false, "flush C stop C", "AC*")]
    [InlineData("AB", false, false, "flush stop", "A*")]
    [InlineData("AB", true, false, "flush stop", "A*")]
    [InlineData("ABC", false, true, "flush C stop C", "AC*")]
    [InlineData("AB", false, true, "flush stop", "A*")]
    public async Task AWithdrawnTrackAlreadyPlayingGivesWay(
        string item, bool apart, bool taken, string sent, string shown)
    {
        FakeEngine engine = await this.PlayAsync(item);
        engine.Report('A', SourceComplete);
        await engine.TakeAsync();
        await this.EditAsync("remove 1");
        string withdrawal = taken ? $"{await engine.TakeAsync()} " : string.Empty;
        if (apart)
            engine.Report('A', TrackEnded);
        engine.Report('B', Started);
        Assert.Equal(sent, withdrawal + await engine.TakeAsync());
        engine.Report(item[^1], Started);
        Assert.Equal(shown, this.Shown());
        Assert.Equal(item.Length == 3 ? PlayState.Playing : PlayState.Stopped, this.Snapshot().Player.State);
    }

    /// <summary>
    /// The current track removed in pause leaves the pause at the start of the one that takes its place, also when the
    /// engine had gone on to it; without another track the player stops
    /// </summary>
    /// <param name="item">The queue</param>
    /// <param name="index">The index of the track removed, once the first one is paused</param>
    /// <param name="sent">The commands from the removal on</param>
    /// <param name="shown">The queue at the end</param>
    /// <param name="state">What the player does at the end</param>
    [Theory]
    [InlineData("ABC", 0, "stop", "B*C", PlayState.Paused)]
    [InlineData("ABC", 1, "flush C stop", "AC*", PlayState.Paused)]
    [InlineData("A", 0, "stop", "", PlayState.Stopped)]
    public async Task ATrackRemovedInPauseLeavesThePause(
        string item, int index, string sent, string shown, PlayState state)
    {
        FakeEngine engine = await this.PlayAsync(item);
        engine.Report('A', SourceComplete);
        await engine.TakeAsync();
        await this.SendAsync(new PlayerCommand.Pause());
        Assert.Equal("pause status", await engine.TakeAsync());
        await this.EditAsync($"remove {index}");
        if (index == 1)
            engine.Report('B', Started);
        Assert.Equal(sent, await engine.TakeAsync());
        Assert.Equal((state, shown), (this.Snapshot().Player.State, this.Shown()));
        if (state == PlayState.Paused)
        {
            await this.SendAsync(new PlayerCommand.Play());
            Assert.Equal($"{shown[shown.IndexOf('*') - 1]}", await engine.TakeAsync());
        }
    }

    /// <summary>
    /// The edits of a stopped or paused player start nothing; items chosen to play next, sent from the last to the
    /// first, stand after the current track in their order
    /// </summary>
    [Fact]
    public async Task EditsNeverStartThePlayback()
    {
        FakeEngine engine = new FakeEngine(this._control.Connect(s_player));
        await this.EditAsync("add AD");
        await this.EditAsync("next C");
        await this.EditAsync("next B");
        Assert.Equal("v0", await engine.TakeAsync());
        Assert.Equal("A*BCD", this.Shown());

        await this.SendAsync(new PlayerCommand.Play());
        await engine.TakeAsync();
        engine.Report('A', Started);
        await this.SendAsync(new PlayerCommand.Pause());
        await this.EditAsync("remove 0");
        Assert.Equal("pause status stop", await engine.TakeAsync());
        Assert.Equal((PlayState.Paused, "B*CD"), (this.Snapshot().Player.State, this.Shown()));
    }

    /// <summary>
    /// The shuffle puts the current track first and everything else behind it, and gives the order of the queue back
    /// when it goes off; a track added is shuffled in, and one to play next follows the current one and then the queue
    /// </summary>
    [Fact]
    public async Task TheShuffleKeepsTheCurrentTrackFirst()
    {
        FakeEngine engine = await this.PlayAsync("ABCDEFGHAB");
        QueuePage third = await this._control.GetQueueAsync("p", 2, 1, CancellationToken.None);
        await this.SendAsync(new PlayerCommand.PlayFromQueue(third.Items[0].Id));
        Assert.Equal("stop C", await engine.TakeAsync());
        engine.Report('C', Started, SourceComplete);
        Assert.Equal("D", await engine.TakeAsync());

        await this.SendAsync(new PlayerCommand.SetShuffle(true));
        Assert.StartsWith("C*", this.Shown());
        Assert.Equal("*AABBCDEFGH", string.Concat(this.Shown().Order()));
        await this.EditAsync("add I");
        Assert.StartsWith("C*", this.Shown());
        await this.EditAsync("next XY");
        Assert.StartsWith("C*XY", this.Shown());
        Assert.EndsWith("flush X", await engine.TakeAsync());
        await this.EditAsync("move 2 1");
        Assert.StartsWith("C*YX", this.Shown());

        await this.SendAsync(new PlayerCommand.SetShuffle(false));
        Assert.Equal("ABC*DEFGHABIXY", this.Shown());
        Assert.Equal("flush Y flush D", await engine.TakeAsync());
        Assert.False(this.Snapshot().Player.Shuffle);
    }

    /// <summary>
    /// With the shuffle on, a play from a track starts with it, a play of the whole starts anywhere, and a shuffled
    /// play leaves the shuffle on
    /// </summary>
    [Fact]
    public async Task AShuffledPlayStartsWithTheTrackAskedFor()
    {
        FakeEngine engine = await this.PlayAsync("A");
        await this._control.PlayAsync("p", new ItemPlay("BCDEFGH", ItemAction.PlayShuffled), CancellationToken.None);
        Assert.Equal(1, this.Shown().IndexOf('*'));
        Assert.True(this.Snapshot().Player.Shuffle);
        await this._control.PlayAsync("p", new ItemPlay("BCDEFGH", ItemAction.PlayNow, 3), CancellationToken.None);
        Assert.StartsWith("E*", this.Shown());
        Assert.EndsWith("stop E", await engine.TakeAsync());
    }

    /// <summary>
    /// A player that comes back goes on from the last position heard when it was playing, and stays paused or stopped
    /// otherwise; an output it has not had before, which the engine sets to volume 0, changes nothing of it
    /// </summary>
    /// <param name="command">The command before the player leaves</param>
    /// <param name="state">What the player does once it is back</param>
    /// <param name="taken">The commands of the new session</param>
    [Theory]
    [InlineData(null, PlayState.Loading, "v30 B42")]
    [InlineData(typeof(PlayerCommand.Pause), PlayState.Paused, "v30")]
    [InlineData(typeof(PlayerCommand.Stop), PlayState.Stopped, "v30")]
    public async Task APlayerThatComesBackGoesOnAsItWas(Type? command, PlayState state, string taken)
    {
        FakeEngine engine = await this.PlayAsync("ABC");
        this._control.Attach(s_player).Send(30);
        await this.SendAsync(new PlayerCommand.Next());
        await engine.TakeAsync();
        engine.Report('B', Started);
        engine.Heard('B', 42, 70);
        if (command is not null)
            await this.SendAsync((PlayerCommand)Activator.CreateInstance(command)!);
        engine.Report('B', SourceComplete);
        await engine.CloseAsync();
        Assert.Empty(this._control.Players.Current.Value);
        await Assert.ThrowsAsync<ControlException>(() => this.SendAsync(new PlayerCommand.Play()));

        FakeEngine back = new FakeEngine(this._control.Connect(s_player));
        Assert.Equal(taken, await back.TakeAsync());
        this._control.Attach(s_player).Send(0);
        Assert.Equal("v0", await back.TakeAsync());
        Assert.Equal((state, "AB*C"), (this.Snapshot().Player.State, this.Shown()));
        if (state == PlayState.Paused)
        {
            await this.SendAsync(new PlayerCommand.Play());
            Assert.StartsWith("B42", await back.TakeAsync());
        }
    }

    /// <summary>
    /// The volume the engine sets on a new output comes back once on the session, and ends a mute as any volume does;
    /// the steps of a muted player start from silence
    /// </summary>
    [Fact]
    public async Task AVolumeComesBackOnceAndEndsTheMute()
    {
        FakeEngine engine = new FakeEngine(this._control.Connect(s_player));
        Assert.Equal("v0", await engine.TakeAsync());
        await this.SendAsync(new PlayerCommand.SetVolume(QueueControl.VolumeCurve.LevelOf(60)));
        await this.SendAsync(new PlayerCommand.SetMute(true));
        Assert.Equal("v60 mute", await engine.TakeAsync());
        Assert.True(this.Snapshot().Player.Volume.Muted);
        await this.SendAsync(new PlayerCommand.StepVolume(3));
        Assert.Equal("v3", await engine.TakeAsync());
        await this.SendAsync(new PlayerCommand.SetMute(true));
        Assert.Equal(0, this._control.Attach(s_player).Send(0));
        Assert.Equal("mute v0", await engine.TakeAsync());
        Assert.False(this.Snapshot().Player.Volume.Muted);
    }

    /// <summary>
    /// The music server is told what is heard: a track that is only ready is not, a seek goes on with the same
    /// listening and counts the seconds heard alone, and a track that gives way to the next one was heard to its end
    /// </summary>
    [Fact]
    public async Task OnlyWhatIsHeardIsTold()
    {
        FakeEngine engine = await this.PlayAsync("ABC");
        engine.Heard('A', 4, 4);
        engine.Heard('A', 12, 12);
        engine.Report('A', SourceComplete);
        Assert.Equal("B", await engine.TakeAsync());
        Assert.Equal("AS0 AP12", await this._control.ToldAsync(2));
        await this.SendAsync(new PlayerCommand.Seek(70));
        Assert.Equal("stop A70", await engine.TakeAsync());
        engine.Report('A', Started);
        engine.Heard('A', 5, 5);
        engine.Report('A', SourceComplete);
        Assert.Equal("B", await engine.TakeAsync());
        engine.Report('B', Started);
        Assert.Equal("AE42 BS0", await this._control.ToldAsync(2));
        engine.Heard('B', 3, 5);
        await this.SendAsync(new PlayerCommand.Next());
        Assert.Equal("BE3", await this._control.ToldAsync(1));
        Assert.Equal("stop C", await engine.TakeAsync());
        engine.Report('C', Started);
        await this.EditAsync("remove 2");
        Assert.Equal("CS0 CE0", await this._control.ToldAsync(2));
    }

    /// <summary>
    /// A player that goes away ends what it was hearing, and goes on with the same listening once it is back at the
    /// same track, by itself or from its pause; the track that follows is another one
    /// </summary>
    /// <param name="paused">Whether the player was paused when it went away</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APlayerThatComesBackGoesOnWithItsListening(bool paused)
    {
        FakeEngine engine = await this.PlayAsync("AB");
        engine.Heard('A', 4, 4);
        if (paused)
            await this.SendAsync(new PlayerCommand.Pause());
        await engine.CloseAsync();
        Assert.Equal(paused ? "AS0 A=4 AE4" : "AS0 AE4", await this._control.ToldAsync(paused ? 3 : 2));
        FakeEngine back = new FakeEngine(this._control.Connect(s_player));
        if (paused)
            await this.SendAsync(new PlayerCommand.Play());
        Assert.Equal("v0 A4", await back.TakeAsync());
        back.Report('A', Started);
        back.Heard('A', 9, 9);
        await this.SendAsync(new PlayerCommand.Next());
        await back.TakeAsync();
        back.Report('B', Started);
        Assert.Equal("AP4 AP13 AE13 BS0", await this._control.ToldAsync(4));
        Assert.Equal(2, this._control.Listenings.Distinct().Count());
    }

    /// <summary>
    /// A track asked for after a player came back, before it is heard, ends once
    /// </summary>
    [Fact]
    public async Task AnEndedListeningIsNotEndedAgain()
    {
        FakeEngine engine = await this.PlayAsync("AB");
        await engine.CloseAsync();
        this._control.Connect(s_player);
        await this.SendAsync(new PlayerCommand.Pause());
        await this.SendAsync(new PlayerCommand.Stop());
        Assert.Equal("AS0 AE0", await this._control.ToldAsync(2));
    }

    /// <summary>
    /// The pause of what is heard is told, and that it goes on, also from another position
    /// </summary>
    [Fact]
    public async Task APauseIsTold()
    {
        FakeEngine engine = await this.PlayAsync("AB");
        engine.Heard('A', 4, 4);
        await this.SendAsync(new PlayerCommand.Pause());
        await this.SendAsync(new PlayerCommand.Play());
        await this.SendAsync(new PlayerCommand.Pause());
        await this.SendAsync(new PlayerCommand.Seek(50));
        await this.SendAsync(new PlayerCommand.Play());
        Assert.Equal("pause status resume pause status stop A50", await engine.TakeAsync());
        engine.Report('A', Started);
        Assert.Equal("AS0 A=4 AP4 A=4 AP4", await this._control.ToldAsync(5));
    }

    /// <summary>
    /// A listening that fails in a way nobody foresaw leaves those that follow it
    /// </summary>
    [Fact]
    public async Task AListeningThatFailsLeavesTheOthers()
    {
        FakeEngine engine = await this.PlayAsync("AB");
        await this.SendAsync(new PlayerCommand.Next());
        Assert.Equal("stop B", await engine.TakeAsync());
        engine.Report('B', Started);
        this._control.Answer = track => track == "A" ? throw new InvalidOperationException() : Task.CompletedTask;
        Assert.Equal("BS0", await this._control.ToldAsync(1));
    }

    /// <summary>
    /// A music server that refuses the credentials is told no listening
    /// </summary>
    [Fact]
    public async Task ARefusingServerIsToldNothing()
    {
        List<string> told = new List<string>();
        this._control.Answer = track =>
        {
            told.Add(track);
            return Task.CompletedTask;
        };
        Track track = new Track("A", "A", null, null, 100, null, null, null, false);
        Listening listening = new Listening(s_player.Id, track, ListeningStage.Progress, DateTimeOffset.UnixEpoch, 10, 10);
        await this._control.ReportAsync(listening, CancellationToken.None);
        this._control.State.Publish(ControlState.CredentialsRejected);
        await this._control.ReportAsync(listening, CancellationToken.None);
        Assert.Equal(["A"], told);
    }

    /// <summary>
    /// A favorite the music server fails to give goes in the log as such, and leaves what is told of the track
    /// </summary>
    [Fact]
    public async Task AFavoriteThatIsNotReadIsNotAListening()
    {
        await this._control.ReadFavoriteAsync(
            "A", () => throw new ControlException(ControlErrorKind.Failed, "no"));
        Assert.Equal("Letters favorite not read track=A reason=no", Assert.Single(this._log.Lines));
    }

    /// <summary>
    /// A control connects from its start, and one whose session failed in a way nobody foresaw shows the server as away
    /// and connects again
    /// </summary>
    [Fact]
    public async Task AFailedSessionIsFollowedByAnother()
    {
        Assert.Equal(ControlState.Connecting, this._control.State.Current.Value);
        TaskCompletionSource again = new TaskCompletionSource();
        int sessions = 0;
        this._control.Open(stop =>
        {
            if (++sessions == 1)
                throw new InvalidOperationException();

            again.TrySetResult();
            return Task.Delay(Timeout.Infinite, stop);
        });
        await again.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ControlState.Unreachable, this._control.State.Current.Value);
        await this._control.DisposeAsync();
        Assert.True(this._control.Released);
    }

    /// <summary>
    /// A favorite shows on the current track once the music server took it, and stays when the server refuses the
    /// change
    /// </summary>
    [Fact]
    public async Task AFavoriteShowsOnceTheServerTookIt()
    {
        await this.PlayAsync("AB");
        await this.SendAsync(new PlayerCommand.AddFavorite());
        Assert.True(this.Snapshot().NowPlaying!.Favorite);
        this._control.Answer = _ => throw new ControlException(ControlErrorKind.Failed, "no");
        await Assert.ThrowsAsync<ControlException>(() => this.SendAsync(new PlayerCommand.RemoveFavorite()));
        Assert.True(this.Snapshot().NowPlaying!.Favorite);
    }

    /// <summary>
    /// What the server had before the user changed a favorite does not undo the change; what it has after it shows
    /// </summary>
    [Fact]
    public async Task AFavoriteReadBeforeAChangeIsOld()
    {
        await this.PlayAsync("AB");
        TaskCompletionSource<bool> read = new TaskCompletionSource<bool>();
        Task reading = this._control.ReadFavoriteAsync("A", () => read.Task);
        await this.SendAsync(new PlayerCommand.AddFavorite());
        read.SetResult(false);
        await reading;
        Assert.True(this.Snapshot().NowPlaying!.Favorite);

        await this._control.ReadFavoriteAsync("A", () => Task.FromResult(false));
        Assert.False(this.Snapshot().NowPlaying!.Favorite);
    }

    /// <summary>
    /// The queue is saved in the order it plays
    /// </summary>
    [Fact]
    public async Task TheQueueIsSavedAsItPlays()
    {
        await this.PlayAsync("ABC");
        await this.EditAsync("move 2 1");
        string saved = "";
        this._control.Answer = item =>
        {
            saved = item;
            return Task.CompletedTask;
        };
        await this.SendAsync(new PlayerCommand.SaveQueue("mine:"));
        Assert.Equal("mine:ACB", saved);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Connects the player and plays an item until its first track is heard
    /// </summary>
    /// <param name="item">The letters of the tracks</param>
    /// <returns>The engine of the player</returns>
    private async Task<FakeEngine> PlayAsync(string item)
    {
        FakeEngine engine = new FakeEngine(this._control.Connect(s_player));
        await this.LoadAsync(item);
        Assert.Equal($"v0 {item[0]}", await engine.TakeAsync());
        engine.Report(item[0], SourceConnected, Started);
        return engine;
    }

    /// <summary>
    /// Plays an item now
    /// </summary>
    /// <param name="item">The letters of the tracks</param>
    private Task LoadAsync(string item) =>
        this._control.PlayAsync("p", new ItemPlay(item, ItemAction.PlayNow), CancellationToken.None);

    /// <summary>
    /// Changes the queue
    /// </summary>
    /// <param name="edit">
    /// <c>remove</c> with an index, <c>move</c> with two, <c>next</c> or <c>add</c> with an item, or <c>clear</c>
    /// </param>
    private Task EditAsync(string edit)
    {
        string[] words = edit.Split(' ');
        return words[0] switch
        {
            "remove" => this.SendAsync(new PlayerCommand.RemoveFromQueue(int.Parse(words[1]))),
            "move" => this.SendAsync(new PlayerCommand.MoveInQueue(int.Parse(words[1]), int.Parse(words[2]))),
            "clear" => this.SendAsync(new PlayerCommand.ClearQueue()),
            _ => this._control.PlayAsync(
                "p",
                new ItemPlay(words[1], words[0] == "next" ? ItemAction.PlayNext : ItemAction.AddToQueue),
                CancellationToken.None),
        };
    }

    /// <summary>
    /// Sends the player a command
    /// </summary>
    /// <param name="command">The command</param>
    private Task SendAsync(PlayerCommand command) => this._control.ExecuteAsync("p", command, CancellationToken.None);

    /// <summary>
    /// What the player shows
    /// </summary>
    /// <returns>The snapshot</returns>
    private PlayerSnapshot Snapshot() => this._control.Snapshot("p")!;

    /// <summary>
    /// The queue as its letters, with a star after the current one
    /// </summary>
    /// <returns>The text</returns>
    private string Shown()
    {
        QueuePage page = this._control.GetQueueAsync("p", 0, 100, CancellationToken.None).Result;
        string letters = string.Concat(page.Items.Select(item => item.Line1));
        return this.Snapshot().Queue.CurrentIndex is int current ? letters.Insert(current + 1, "*") : letters;
    }

    #endregion
}
