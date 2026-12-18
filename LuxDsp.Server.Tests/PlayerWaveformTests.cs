// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Pipeline;
using LuxDsp.Server.Live;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The envelope of the track of the control that a LuxDSP player builds from the streams it plays: seeks, new tracks,
/// gapless tracks and the points read ahead of what is heard
/// </summary>
public sealed class PlayerWaveformTests
{
    #region Constants

    /// <summary>
    /// The front rate of the streams
    /// </summary>
    private const uint Rate = 44_100;

    #endregion

    #region Public methods

    /// <summary>
    /// A seek back shows at once what was heard behind the new position; from there the new stream writes over it,
    /// while the rest stays as it was heard
    /// </summary>
    [Fact]
    public void ASeekBackWritesOverFromWhereItResumes()
    {
        Player player = new Player();
        player.Play(new Stream("x", 100, 0), 1, 0, 10, 100);
        M.Waveform first = player.Model();
        player.Play(new Stream("x", 100, 5), 1, 5, 7, 50);

        M.Waveform waveform = player.Model();
        byte[] left = Convert.FromBase64String(waveform.Left);
        Assert.Equal(first.Track, waveform.Track);
        Assert.All(left[..20], value => Assert.Equal(100, value));
        Assert.All(left[20..28], value => Assert.Equal(50, value));
        Assert.All(left[28..40], value => Assert.Equal(100, value));
        Assert.All(left[40..], value => Assert.Equal(0, value));
    }

    /// <summary>
    /// After a seek back the control still tells the old position for a while: the new stream waits for the new one
    /// and writes where it resumes
    /// </summary>
    [Fact]
    public void AStalePositionAfterASeekIsNotTaken()
    {
        Player player = new Player();
        player.Play(new Stream("x", 100, 0), 1, 0, 40, 100);
        player.Play(new Stream("x", 100, 5), 1, 5, 10, 50, stale: 40);

        byte[] left = Convert.FromBase64String(player.Model().Left);
        Assert.All(left[..20], value => Assert.Equal(100, value));
        Assert.All(left[20..40], value => Assert.Equal(50, value));
        Assert.All(left[40..160], value => Assert.Equal(100, value));
    }

    /// <summary>
    /// A seek ahead leaves what it skipped unknown, including what the stream before it had read ahead and never
    /// played
    /// </summary>
    [Fact]
    public void ASeekAheadLeavesTheSkippedPartUnknown()
    {
        Player player = new Player();
        // The first stream reads 20 s and is heard for 10
        player.Play(new Stream("x", 100, 0), 1, 0, 10, 100, read: 20);
        Assert.Equal(100, Convert.FromBase64String(player.Model().Left)[60]);
        player.Play(new Stream("x", 100, 30), 1, 30, 32, 80);

        byte[] left = Convert.FromBase64String(player.Model().Left);
        Assert.All(left[..40], value => Assert.Equal(100, value));
        Assert.All(left[40..120], value => Assert.Equal(0, value));
        Assert.All(left[120..128], value => Assert.Equal(80, value));
    }

    /// <summary>
    /// Another track of the control starts a new envelope, and so does the same track played again from its start
    /// </summary>
    [Fact]
    public void ANewTrackOrARestartStartsANewEnvelope()
    {
        Player player = new Player();
        player.Play(new Stream("x", 100, 0), 1, 0, 10, 100);
        ulong first = player.Model().Track;
        player.Play(new Stream("y", 60, 0), 1, 0, 2, 40);
        M.Waveform other = player.Model();
        player.Play(new Stream("y", 60, 0), 1, 0, 2, 30);
        M.Waveform again = player.Model();

        Assert.True(other.Track > first);
        Assert.Equal(60, other.Duration);
        Assert.All(Convert.FromBase64String(other.Left)[..8], value => Assert.Equal(40, value));
        Assert.All(Convert.FromBase64String(other.Left)[8..], value => Assert.Equal(0, value));
        Assert.True(again.Track > other.Track);
        Assert.All(Convert.FromBase64String(again.Left)[..8], value => Assert.Equal(30, value));
    }

    /// <summary>
    /// The points of the next gapless track, read while the one before it plays, go to its own envelope
    /// </summary>
    [Fact]
    public void TheNextGaplessTrackKeepsItsOwnPoints()
    {
        Player player = new Player();
        Stream stream = new Stream("x", 100, 0);
        // The next track is read while the first one plays
        player.Play(stream, 1, 0, 10, 100, nextTrack: 77);
        Assert.All(Convert.FromBase64String(player.Model().Left)[..40], value => Assert.Equal(100, value));
        player.Play(stream with { Identity = "y", Offset = 0 }, 2, 0, 1, 0, read: 0);

        byte[] left = Convert.FromBase64String(player.Model().Left);
        Assert.All(left[..8], value => Assert.Equal(77, value));
        Assert.All(left[8..], value => Assert.Equal(0, value));
    }

    /// <summary>
    /// A long track takes a longer step, so that its envelope keeps to 2048 bytes, each the mean of its steps
    /// </summary>
    [Fact]
    public void ALongTrackTakesALongerStep()
    {
        Player player = new Player();
        player.Play(new Stream("x", 1024, 0), 1, 0, 10, 100, loud: 2);

        M.Waveform waveform = player.Model();
        byte[] left = Convert.FromBase64String(waveform.Left);
        Assert.Equal(0.5, waveform.Step);
        Assert.Equal(2048, left.Length);
        // Every other step of 0.25 s is louder: each byte of 0.5 s holds one of each
        Assert.All(left[..20], value => Assert.Equal(150, value));
    }

    /// <summary>
    /// Without a track with a duration on the control, or with the track failed, there is no envelope
    /// </summary>
    [Fact]
    public void NoTrackOrAFailedTrackGivesNoEnvelope()
    {
        PlayerWaveform waveform = new PlayerWaveform();
        WaveformMeter meter = new WaveformMeter(new Front.Pcm(Rate), () => true);
        for (int tick = 0; tick < 12; tick++)
            waveform.Update(new WaveformReading(meter, new HeardPosition(1, tick * 0.25), [new WaveformPoint(1, (ulong)tick * Rate / 4, 100, 100)], null, false, tick * 0.25));
        Assert.Null(waveform.Model());

        Player player = new Player();
        player.Play(new Stream("x", 100, 0), 1, 0, 10, 100);
        Assert.Null(player.Fail());
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A stream of the control's track <paramref name="Identity"/> of <paramref name="Duration"/> seconds, which starts
    /// at <paramref name="Offset"/> of it
    /// </summary>
    /// <param name="Identity">The track of the control</param>
    /// <param name="Duration">Its duration</param>
    /// <param name="Offset">Where the stream starts in it</param>
    private sealed record Stream(string Identity, double Duration, double Offset)
    {
        /// <summary>
        /// The meter of the stream
        /// </summary>
        public WaveformMeter Meter { get; init; } = new WaveformMeter(new Front.Pcm(Rate), () => true);
    }

    /// <summary>
    /// A player read every 250 ms
    /// </summary>
    private sealed class Player
    {
        /// <summary>
        /// The envelope under test
        /// </summary>
        private readonly PlayerWaveform _waveform = new PlayerWaveform();

        /// <summary>
        /// The instant of the next reading
        /// </summary>
        private double _now;

        /// <summary>
        /// The last reading
        /// </summary>
        private WaveformReading? _last;

        /// <summary>
        /// Plays track <paramref name="trackId"/> of <paramref name="stream"/> from <paramref name="from"/> to
        /// <paramref name="to"/> seconds of the control's track. The meter reads <paramref name="read"/> seconds of it
        /// at once, every step at <paramref name="level"/>, with every <paramref name="loud"/>-th one at 200, and as
        /// many of the next track at <paramref name="nextTrack"/>. The control still tells <paramref name="stale"/> for
        /// the first second of the stream, as Roon does after a seek
        /// </summary>
        public void Play(Stream stream, ulong trackId, double from, double to, byte level, double? read = null, byte? nextTrack = null, int loud = 0, double? stale = null)
        {
            List<WaveformPoint> points = [];
            int steps = (int)Math.Round((read ?? to - from) * 4);
            for (int step = 0; step < steps; step++)
            {
                byte value = loud > 0 && step % loud == 0 ? (byte)200 : level;
                points.Add(new WaveformPoint(trackId, (ulong)step * Rate / 4, value, value));
            }
            if (nextTrack is byte next)
            {
                for (int step = 0; step < 8; step++)
                    points.Add(new WaveformPoint(trackId + 1, (ulong)step * Rate / 4, next, next));
            }
            for (double heard = 0; heard <= to - from + 1e-9; heard += 0.25)
            {
                ControlTrack track = new ControlTrack(stream.Identity, stream.Duration, heard < 1 && stale is double old ? old : Math.Floor(stream.Offset + heard));
                this._last = new WaveformReading(stream.Meter, new HeardPosition(trackId, heard), points, track, false, this._now);
                this._waveform.Update(this._last);
                points = [];
                this._now += 0.25;
            }
        }

        /// <summary>
        /// The track fails
        /// </summary>
        /// <returns>The envelope then</returns>
        public M.Waveform? Fail()
        {
            this._waveform.Update(this._last! with { Points = [], Failed = true });
            return this._waveform.Model();
        }

        /// <summary>
        /// The envelope now
        /// </summary>
        public M.Waveform Model() => this._waveform.Model() ?? throw new InvalidOperationException("no envelope");
    }

    #endregion
}
