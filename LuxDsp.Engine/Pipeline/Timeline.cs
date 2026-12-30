// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol.Messages;

namespace LuxDsp.Engine.Pipeline;

/// <summary>
/// Output position <paramref name="Output"/> of <paramref name="Epoch"/> plays front unit <paramref name="Unit"/>
/// </summary>
/// <param name="Epoch">The epoch the anchor maps</param>
/// <param name="Output">The output position</param>
/// <param name="Unit">The front unit it plays</param>
/// <param name="OutputRate">Output units per second</param>
/// <param name="FrontRate">Front units per second</param>
internal readonly record struct Anchor(WireU64 Epoch, ulong Output, ulong Unit, uint OutputRate, uint FrontRate)
{
    #region Public methods

    /// <summary>
    /// The output position that plays front unit <paramref name="unit"/>
    /// </summary>
    /// <param name="unit">The front unit</param>
    /// <returns>The output position, saturated</returns>
    public ulong OutputOf(ulong unit) => unit >= this.Unit
        ? SaturatingAdd(this.Output, Scale(unit - this.Unit, this.OutputRate, this.FrontRate))
        : SaturatingSub(this.Output, Scale(this.Unit - unit, this.OutputRate, this.FrontRate));

    /// <summary>
    /// The first output position past <paramref name="unit"/>: the end of a track counts the output frame its last unit
    /// falls in
    /// </summary>
    /// <param name="unit">The front unit</param>
    /// <returns>The output position, saturated</returns>
    public ulong OutputAfter(ulong unit)
    {
        ulong output = this.OutputOf(unit);
        return unit > this.Unit && (UInt128)(unit - this.Unit) * this.OutputRate % this.FrontRate != 0 ? SaturatingAdd(output, 1) : output;
    }

    /// <summary>
    /// The front unit that output position <paramref name="output"/> plays
    /// </summary>
    /// <param name="output">The output position</param>
    /// <returns>The front unit, saturated</returns>
    public ulong UnitOf(ulong output) => output >= this.Output
        ? SaturatingAdd(this.Unit, Scale(output - this.Output, this.FrontRate, this.OutputRate))
        : SaturatingSub(this.Unit, Scale(this.Output - output, this.FrontRate, this.OutputRate));

    #endregion

    #region Private methods

    /// <summary>
    /// <paramref name="units"/> times <paramref name="to"/> over <paramref name="from"/>, saturated
    /// </summary>
    /// <param name="units">The units to convert</param>
    /// <param name="to">The rate converted to</param>
    /// <param name="from">The rate converted from</param>
    /// <returns>The converted units</returns>
    private static ulong Scale(ulong units, uint to, uint from)
    {
        UInt128 scaled = (UInt128)units * to / from;
        return scaled > ulong.MaxValue ? ulong.MaxValue : (ulong)scaled;
    }

    /// <summary>
    /// <paramref name="left"/> plus <paramref name="right"/>, saturated at the largest value
    /// </summary>
    /// <param name="left">The first addend</param>
    /// <param name="right">The second addend</param>
    /// <returns>The sum</returns>
    private static ulong SaturatingAdd(ulong left, ulong right) => ulong.MaxValue - left < right ? ulong.MaxValue : left + right;

    /// <summary>
    /// <paramref name="left"/> minus <paramref name="right"/>, saturated at zero
    /// </summary>
    /// <param name="left">The minuend</param>
    /// <param name="right">The subtrahend</param>
    /// <returns>The difference</returns>
    private static ulong SaturatingSub(ulong left, ulong right) => left > right ? left - right : 0;

    #endregion
}

/// <summary>
/// A track boundary the player has played past
/// </summary>
internal abstract record TimelineEvent
{
    #region Constructor

    /// <summary>
    /// Only the nested events derive from it
    /// </summary>
    private TimelineEvent()
    {
    }

    #endregion

    #region Properties

    /// <summary>
    /// The track the boundary belongs to
    /// </summary>
    public abstract ulong TrackId { get; }

    #endregion

    #region Nested classes

    /// <summary>
    /// The player has played the start of a track
    /// </summary>
    /// <param name="TrackId">The track</param>
    public sealed record TrackStarted(ulong TrackId) : TimelineEvent
    {
        /// <inheritdoc/>
        public override ulong TrackId { get; } = TrackId;
    }

    /// <summary>
    /// The player has played the end of a track
    /// </summary>
    /// <param name="TrackId">The track</param>
    public sealed record TrackEnded(ulong TrackId) : TimelineEvent
    {
        /// <inheritdoc/>
        public override ulong TrackId { get; } = TrackId;
    }

    #endregion
}

/// <summary>
/// The boundaries an observation passed
/// </summary>
/// <param name="Events">The starts and ends passed, in order</param>
/// <param name="HasMore">The batch limit left some for the next observation</param>
internal sealed record Observation(List<TimelineEvent> Events, bool HasMore);

/// <summary>
/// The front units played of the current track
/// </summary>
/// <param name="Units">The units played</param>
/// <param name="Rate">Front units per second</param>
internal readonly record struct ElapsedUnits(ulong Units, uint Rate);

/// <summary>
/// Where the tracks not heard yet were taken off the timeline
/// </summary>
/// <param name="Kept">The last track left; <see langword="null"/> when every track left has been played past</param>
/// <param name="Start">
/// The front unit the first track taken off started at; <see langword="null"/> when none was
/// </param>
/// <param name="Output">The output position of that unit; <see langword="null"/> outside the playing epoch</param>
internal readonly record struct TimelineCut(ulong? Kept, ulong? Start, ulong? Output);

/// <summary>
/// Boundaries of the tracks of a stream, in units of its front, and where the playing epoch puts them: its chain
/// reads the tracks one after the other, so the anchor maps every one of them. Safe to share between tasks.
/// </summary>
internal sealed class Timeline
{
    #region Constants

    /// <summary>
    /// Tracks the timeline holds before refusing new ones
    /// </summary>
    private const int BoundaryLimit = 65_536;

    /// <summary>
    /// Events reported by one observation at most
    /// </summary>
    private const int ObservationBatch = 256;

    #endregion

    #region Fields

    /// <summary>
    /// Guards the boundaries and the anchor
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// The tracks not yet played past, in order
    /// </summary>
    private readonly List<Boundary> _boundaries = [];

    /// <summary>
    /// The front as the playing epoch maps it
    /// </summary>
    private Anchor? _anchor;

    #endregion

    #region Public methods

    /// <summary>
    /// The front as the playing epoch maps it
    /// </summary>
    /// <param name="anchor">The anchor of the playing epoch</param>
    public void SetAnchor(Anchor anchor)
    {
        lock (this._gate)
        {
            this._anchor = anchor;
        }
    }

    /// <summary>
    /// The front unit that <paramref name="position"/> of <paramref name="epoch"/> plays
    /// </summary>
    /// <param name="epoch">The epoch of the position</param>
    /// <param name="position">The output position</param>
    /// <returns>The front unit, or <see langword="null"/> when <paramref name="epoch"/> is not the playing one</returns>
    public ulong? Locate(WireU64 epoch, ulong position)
    {
        lock (this._gate)
        {
            return this._anchor is Anchor anchor && anchor.Epoch == epoch ? anchor.UnitOf(position) : null;
        }
    }

    /// <summary>
    /// The track that holds front unit <paramref name="unit"/>, while the timeline keeps it
    /// </summary>
    /// <param name="unit">The front unit</param>
    /// <returns>The track, or <see langword="null"/> when the timeline holds none there</returns>
    public ulong? TrackAt(ulong unit)
    {
        lock (this._gate)
        {
            for (int index = this._boundaries.Count - 1; index >= 0; index--)
            {
                if (this._boundaries[index].Start <= unit)
                    return this._boundaries[index].TrackId;
            }
            return null;
        }
    }

    /// <summary>
    /// Adds a track that starts at front unit <paramref name="start"/>
    /// </summary>
    /// <param name="trackId">The track</param>
    /// <param name="start">The front unit it starts at</param>
    /// <exception cref="InvalidOperationException">The timeline is full</exception>
    public void Start(ulong trackId, ulong start)
    {
        lock (this._gate)
        {
            if (this._boundaries.Count == BoundaryLimit)
                throw new InvalidOperationException("stream timeline holds too many unplayed tracks");
            this._boundaries.Add(new Boundary { TrackId = trackId, Start = start });
        }
    }

    /// <summary>
    /// Records that the current track has produced audio
    /// </summary>
    /// <param name="trackId">The current track</param>
    /// <exception cref="InvalidOperationException"><paramref name="trackId"/> is not the current track</exception>
    public void Audio(ulong trackId)
    {
        lock (this._gate)
        {
            if (this._boundaries.Count == 0 || this._boundaries[this._boundaries.Count - 1].TrackId != trackId)
                throw new InvalidOperationException("stream audio is not the active source");
            this._boundaries[this._boundaries.Count - 1].HasAudio = true;
        }
    }

    /// <summary>
    /// Ends the current track at front unit <paramref name="end"/>
    /// </summary>
    /// <param name="trackId">The current track</param>
    /// <param name="end">The front unit it ends at</param>
    /// <exception cref="InvalidOperationException"><paramref name="trackId"/> is not the current track, or it has ended</exception>
    public void Complete(ulong trackId, ulong end)
    {
        lock (this._gate)
        {
            Boundary? boundary = this._boundaries.Count == 0 ? null : this._boundaries[this._boundaries.Count - 1];
            if (boundary is null || boundary.End is not null || boundary.TrackId != trackId)
                throw new InvalidOperationException("stream completion is not the active source");
            boundary.End = end;
        }
    }

    /// <summary>
    /// Takes off the tracks that <paramref name="position"/> of <paramref name="epoch"/> has not reached
    /// </summary>
    /// <param name="epoch">The epoch of the position</param>
    /// <param name="position">The output position</param>
    /// <returns>Where the timeline was cut</returns>
    public TimelineCut Withdraw(WireU64 epoch, ulong position)
    {
        lock (this._gate)
        {
            Anchor? anchor = this._anchor is Anchor playing && playing.Epoch == epoch ? playing : null;
            int kept = this._boundaries.FindLastIndex(boundary =>
                boundary.Started
                || (boundary.HasAudio && anchor is Anchor mapped && position > mapped.OutputOf(boundary.Start)));
            ulong? last = kept >= 0 ? this._boundaries[kept].TrackId : null;
            if (kept + 1 == this._boundaries.Count)
                return new TimelineCut(last, null, null);
            ulong start = this._boundaries[kept + 1].Start;
            this._boundaries.RemoveRange(kept + 1, this._boundaries.Count - kept - 1);
            return new TimelineCut(last, start, anchor?.OutputAfter(start));
        }
    }

    /// <summary>
    /// The front units played of the current track at position <paramref name="position"/> of
    /// <paramref name="epoch"/>, at the front's rate. The current track is the last one whose start
    /// <see cref="Observe"/> reported: elapsed restarts together with the track-start notice, and the chain latency,
    /// which the anchor contains, does not count as heard.
    /// </summary>
    /// <param name="epoch">The epoch of the position</param>
    /// <param name="position">The output position</param>
    /// <returns>The units played, or <see langword="null"/> before a start or outside the playing epoch</returns>
    public ElapsedUnits? Elapsed(WireU64 epoch, ulong position)
    {
        lock (this._gate)
        {
            if (this._anchor is not Anchor anchor || anchor.Epoch != epoch)
                return null;
            for (int index = this._boundaries.Count - 1; index >= 0; index--)
            {
                if (this._boundaries[index].Started)
                {
                    ulong unit = anchor.UnitOf(position);
                    ulong start = this._boundaries[index].Start;
                    return new ElapsedUnits(unit > start ? unit - start : 0, anchor.FrontRate);
                }
            }
            return null;
        }
    }

    /// <summary>
    /// The track starts and ends that <paramref name="position"/> of <paramref name="epoch"/> has passed. A
    /// <paramref name="drained"/> epoch played all its output, which may stop short of the last end when the chain
    /// shortens the stream.
    /// </summary>
    /// <param name="epoch">The epoch of the position</param>
    /// <param name="position">The output position</param>
    /// <param name="drained">The epoch played all its output</param>
    /// <returns>The events passed, in order</returns>
    public Observation Observe(WireU64 epoch, ulong position, bool drained)
    {
        List<TimelineEvent> events = new List<TimelineEvent>();
        lock (this._gate)
        {
            if (this._anchor is not Anchor anchor || anchor.Epoch != epoch)
                return new Observation(events, false);
            int index = 0;
            while (index < this._boundaries.Count && events.Count + 2 <= ObservationBatch)
            {
                Boundary boundary = this._boundaries[index];
                ulong start = anchor.OutputOf(boundary.Start);
                if (!boundary.Started
                    && boundary.HasAudio
                    && (drained || position > start)
                    && (boundary.End is not ulong last || last > boundary.Start))
                {
                    boundary.Started = true;
                    events.Add(new TimelineEvent.TrackStarted(boundary.TrackId));
                }
                if (boundary.End is ulong end && (drained || position >= anchor.OutputAfter(end)))
                {
                    events.Add(new TimelineEvent.TrackEnded(boundary.TrackId));
                    this._boundaries.RemoveAt(index);
                }
                else
                {
                    index++;
                }
            }
            return new Observation(events, index < this._boundaries.Count);
        }
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A track of the stream in front units
    /// </summary>
    private sealed class Boundary
    {
        /// <summary>
        /// The track
        /// </summary>
        public required ulong TrackId { get; init; }

        /// <summary>
        /// The front unit it starts at
        /// </summary>
        public required ulong Start { get; init; }

        /// <summary>
        /// The front unit it ends at, once its source is complete
        /// </summary>
        public ulong? End { get; set; }

        /// <summary>
        /// The track has produced audio
        /// </summary>
        public bool HasAudio { get; set; }

        /// <summary>
        /// Its start has been reported
        /// </summary>
        public bool Started { get; set; }
    }

    #endregion
}
