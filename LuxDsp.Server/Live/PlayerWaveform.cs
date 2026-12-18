// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Pipeline;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Live;

/// <summary>
/// The track the control of the music server shows on a player
/// </summary>
/// <param name="Identity">What tells the track from another one</param>
/// <param name="Duration">The duration in seconds, above zero: a track without a duration has no <see cref="ControlTrack"/></param>
/// <param name="Position">The position in seconds the control shows</param>
public sealed record ControlTrack(string Identity, double Duration, double Position);

/// <summary>
/// What a LuxDSP player measured and played, read at one instant
/// </summary>
/// <param name="Stream">The meter of the stream it plays; <see langword="null"/> without one</param>
/// <param name="Heard">The track of the stream it plays and the seconds played of it</param>
/// <param name="Points">The points the meter wrote since the last reading</param>
/// <param name="Track">The track the control shows on it, when it has a duration</param>
/// <param name="Failed">The last track failed</param>
/// <param name="Now">The instant of the reading, in seconds</param>
public sealed record WaveformReading(
    WaveformMeter? Stream,
    HeardPosition? Heard,
    IReadOnlyList<WaveformPoint> Points,
    ControlTrack? Track,
    bool Failed,
    double Now);

/// <summary>
/// The envelope of the current track of the control on one LuxDSP player, from the points of the meters of its streams.
/// A stream that starts takes its place in the track from the position of the control less the time it has played,
/// once two readings at least <see cref="s_settleSeconds"/> apart agree, so that a position the control has not
/// updated yet is not taken. Its points stay provisional over what is known of the track: when the stream changes,
/// only the ones up to where it was heard are kept, so the part a seek skipped stays unknown. A new track of the control,
/// or the same one played again from its start, starts a new envelope. Safe to share between threads.
/// </summary>
public sealed class PlayerWaveform
{
    #region Constants

    /// <summary>
    /// The most bytes of a channel
    /// </summary>
    public const int MaxPoints = 2048;

    /// <summary>
    /// The most points of a stream waiting to be placed
    /// </summary>
    private const int MaxPending = 4096;

    #endregion

    #region Static fields

    /// <summary>
    /// The span of the readings that place a stream
    /// </summary>
    private static readonly double s_settleSeconds = 1.0;

    /// <summary>
    /// How far two readings of the place of a stream may differ: the control may tell the position in whole seconds
    /// </summary>
    private static readonly double s_agreeSeconds = 1.2;

    /// <summary>
    /// A stream placed before this is the track played again from its start
    /// </summary>
    private static readonly double s_restartSeconds = 1.0;

    #endregion

    #region Fields

    /// <summary>
    /// Guards the state
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The points of the stream not placed yet
    /// </summary>
    private readonly List<WaveformPoint> _pending = [];

    /// <summary>
    /// The readings of the place of the current part of the stream, oldest first
    /// </summary>
    private readonly List<(double Now, string Identity, double Offset)> _candidates = [];

    /// <summary>
    /// The stream read last
    /// </summary>
    private WaveformMeter? _stream;

    /// <summary>
    /// The track of the stream heard last
    /// </summary>
    private ulong? _heardTrack;

    /// <summary>
    /// The seconds heard of it
    /// </summary>
    private double _heardSeconds;

    /// <summary>
    /// Where it starts in the track of the control, once placed
    /// </summary>
    private double? _offset;

    /// <summary>
    /// The envelope of the track
    /// </summary>
    private Envelope? _envelope;

    /// <summary>
    /// The value of <see cref="M.Waveform.Track"/> of the last envelope
    /// </summary>
    private ulong _tracks;

    /// <summary>
    /// The track the control showed at the last reading
    /// </summary>
    private ControlTrack? _shown;

    /// <summary>
    /// The last track failed
    /// </summary>
    private bool _failed;

    /// <summary>
    /// The instant of the last reading
    /// </summary>
    private double _now;

    #endregion

    #region Public methods

    /// <summary>
    /// Takes a reading of the player
    /// </summary>
    /// <param name="reading">The reading</param>
    public void Update(WaveformReading reading)
    {
        lock (this._gate)
        {
            this._shown = reading.Track;
            this._failed = reading.Failed;
            this._now = reading.Now;
            if (reading.Stream != this._stream)
            {
                this.EndPart();
                this._stream = reading.Stream;
                this._pending.Clear();
            }
            this._pending.AddRange(reading.Points);
            // A stream that is never placed, such as a radio, keeps only its latest points
            if (this._pending.Count > MaxPending)
                this._pending.RemoveRange(0, this._pending.Count - MaxPending);
            if (reading.Stream is not WaveformMeter stream || reading.Heard is not HeardPosition heard)
                return;

            if (heard.TrackId != this._heardTrack)
            {
                this.EndPart();
                this._heardTrack = heard.TrackId;
            }
            this._heardSeconds = heard.Seconds;
            if (reading.Track is ControlTrack track)
            {
                // A part placed while the control still showed the track before it is placed again
                if (this._envelope?.Identity != track.Identity)
                    this._offset = null;
                if (this._offset is null)
                    this.Settle(track, track.Position - heard.Seconds);
            }
            this.Place(stream.Rate, heard.TrackId);
        }
    }

    /// <summary>
    /// The envelope as the interfaces receive it
    /// </summary>
    /// <returns>The envelope; <see langword="null"/> when the control shows another track, none, or the track failed</returns>
    public M.Waveform? Model()
    {
        lock (this._gate)
        {
            if (this._envelope is not Envelope envelope || this._failed || this._shown?.Identity != envelope.Identity)
                return null;
            double position = this._offset is double offset ? offset + this._heardSeconds : this._shown.Position;
            (string left, string right) = envelope.Encoded();
            return new M.Waveform(envelope.Number, envelope.Step, envelope.Duration, Math.Clamp(position, 0, envelope.Duration), left, right);
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Takes a reading of the place of the current part of the stream and places it once the readings agree; under the
    /// lock
    /// </summary>
    /// <param name="track">The track the control shows</param>
    /// <param name="offset">The place the reading gives</param>
    private void Settle(ControlTrack track, double offset)
    {
        this._candidates.RemoveAll(candidate => candidate.Identity != track.Identity || Math.Abs(candidate.Offset - offset) > s_agreeSeconds);
        this._candidates.Add((this._now, track.Identity, offset));
        if (this._now - this._candidates[0].Now < s_settleSeconds)
            return;

        // The control tells a position no later than the true one: the highest reading is the closest
        double placed = this._candidates.Max(candidate => candidate.Offset);
        this._candidates.Clear();
        this._offset = placed;
        if (this._envelope is not Envelope envelope || envelope.Identity != track.Identity || placed < s_restartSeconds)
        {
            this._envelope = new Envelope(track.Identity, track.Duration, ++this._tracks);
        }
    }

    /// <summary>
    /// Writes the pending points of <paramref name="trackId"/> into the envelope once the part is placed, and drops
    /// the ones of the tracks of the stream before it; under the lock
    /// </summary>
    /// <param name="rate">Front units per second of the stream</param>
    /// <param name="trackId">The track of the stream heard</param>
    private void Place(uint rate, ulong trackId)
    {
        this._pending.RemoveAll(point => point.TrackId < trackId);
        if (this._offset is not double offset || this._envelope is not Envelope envelope)
            return;
        foreach (WaveformPoint point in this._pending)
        {
            if (point.TrackId == trackId)
                envelope.Write(offset + (double)point.Unit / rate, point.Left, point.Right);
        }
        this._pending.RemoveAll(point => point.TrackId == trackId);
    }

    /// <summary>
    /// Ends the current part of the stream: its points up to where it was heard join the envelope, the others are
    /// dropped; under the lock
    /// </summary>
    private void EndPart()
    {
        if (this._offset is double offset)
            this._envelope?.Commit(offset + this._heardSeconds);
        this._heardTrack = null;
        this._heardSeconds = 0;
        this._offset = null;
        this._candidates.Clear();
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// The levels of a track: those known for sure, and those of the current part of the stream over them
    /// </summary>
    private sealed class Envelope
    {
        #region Fields

        /// <summary>
        /// The levels known for sure, left then right
        /// </summary>
        private readonly byte[] _known;

        /// <summary>
        /// The levels of the current part, left then right; 0 where it wrote none
        /// </summary>
        private readonly byte[] _part;

        /// <summary>
        /// The sums of the levels of the steps of the current part that fall in each byte, left then right
        /// </summary>
        private readonly int[] _partSums;

        /// <summary>
        /// The steps of the current part that fall in each byte
        /// </summary>
        private readonly int[] _partSteps;

        /// <summary>
        /// Bytes of a channel
        /// </summary>
        private readonly int _count;

        /// <summary>
        /// The encoding of the last change, until the next one
        /// </summary>
        private (string Left, string Right)? _encoded;

        #endregion

        #region Constructor

        /// <summary>
        /// An envelope of nothing known
        /// </summary>
        /// <param name="identity">What tells the track from another one</param>
        /// <param name="duration">The duration of the track in seconds</param>
        /// <param name="number">The number of the envelope</param>
        public Envelope(string identity, double duration, ulong number)
        {
            this.Identity = identity;
            this.Duration = duration;
            this.Number = number;
            this.Step = Math.Max(WaveformMeter.StepSeconds, duration / MaxPoints);
            this._count = Math.Clamp((int)Math.Ceiling(duration / this.Step), 1, MaxPoints);
            this._known = new byte[this._count * 2];
            this._part = new byte[this._count * 2];
            this._partSums = new int[this._count * 2];
            this._partSteps = new int[this._count];
        }

        #endregion

        #region Public methods

        /// <summary>
        /// Writes the levels of a step of the current part at <paramref name="seconds"/> of the track: a byte is the
        /// mean of the steps that fall in it
        /// </summary>
        /// <param name="seconds">Where the step starts in the track</param>
        /// <param name="left">The level of the left channel</param>
        /// <param name="right">The level of the right channel</param>
        public void Write(double seconds, byte left, byte right)
        {
            if (seconds < 0)
                return;
            int index = (int)(seconds / this.Step);
            if (index >= this._count)
                return;
            int steps = ++this._partSteps[index];
            this._partSums[index] += left;
            this._partSums[this._count + index] += right;
            this._part[index] = (byte)((this._partSums[index] + steps / 2) / steps);
            this._part[this._count + index] = (byte)((this._partSums[this._count + index] + steps / 2) / steps);
            this._encoded = null;
        }

        /// <summary>
        /// Keeps the levels of the current part before <paramref name="heard"/> as known, in place of the earlier ones,
        /// and drops the rest of the part
        /// </summary>
        /// <param name="heard">Where the part was heard up to, in seconds of the track</param>
        public void Commit(double heard)
        {
            for (int index = 0; index < this._count; index++)
            {
                if (this._part[index] != 0 && index * this.Step < heard)
                {
                    this._known[index] = this._part[index];
                    this._known[this._count + index] = this._part[this._count + index];
                }
            }
            Array.Clear(this._part);
            Array.Clear(this._partSums);
            Array.Clear(this._partSteps);
            this._encoded = null;
        }

        /// <summary>
        /// The levels of each channel in base64, the current part over the known ones, encoded once per change
        /// </summary>
        /// <returns>The left and the right channel</returns>
        public (string Left, string Right) Encoded()
        {
            if (this._encoded is (string, string) encoded)
                return encoded;
            byte[] merged = new byte[this._count * 2];
            for (int index = 0; index < merged.Length; index++)
                merged[index] = this._part[index] != 0 ? this._part[index] : this._known[index];
            this._encoded = (Convert.ToBase64String(merged, 0, this._count), Convert.ToBase64String(merged, this._count, this._count));
            return this._encoded.Value;
        }

        #endregion

        #region Properties

        /// <summary>
        /// What tells the track from another one
        /// </summary>
        public string Identity { get; }

        /// <summary>
        /// The duration of the track in seconds
        /// </summary>
        public double Duration { get; }

        /// <summary>
        /// The number of the envelope
        /// </summary>
        public ulong Number { get; }

        /// <summary>
        /// The seconds of the track a byte covers
        /// </summary>
        public double Step { get; }

        #endregion
    }

    #endregion
}
