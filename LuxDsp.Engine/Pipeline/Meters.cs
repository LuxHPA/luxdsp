// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Engine.Pipeline;

/// <summary>
/// Where SoX counted clipped samples
/// </summary>
internal abstract record ClipSource
{
    /// <summary>
    /// Reading the front into the chain
    /// </summary>
    public sealed record Input : ClipSource;

    /// <summary>
    /// An effect of the chain
    /// </summary>
    /// <param name="Name">The effect, as SoX names it</param>
    public sealed record Effect(string Name) : ClipSource;

    /// <summary>
    /// Writing the output format, or the server rounding to it
    /// </summary>
    public sealed record Output : ClipSource;
}

/// <summary>
/// Clipped samples of one source
/// </summary>
/// <param name="Source">Where SoX counted them</param>
/// <param name="Samples">How many samples clipped</param>
internal sealed record Clip(ClipSource Source, ulong Samples);

/// <summary>
/// A buffer's content and size, in milliseconds of audio
/// </summary>
/// <param name="HeldMs">The audio the buffer holds</param>
/// <param name="CapacityMs">The audio the buffer holds when full</param>
public sealed record BufferView(double HeldMs, double CapacityMs);

/// <summary>
/// What the signal path shows of a stream at one instant
/// </summary>
/// <param name="Front">The decoded source held ahead of the chain</param>
/// <param name="OutputQueueMs">Output waiting in the server for the player's credit, in milliseconds</param>
/// <param name="Chain">The chain of the playing track</param>
internal sealed record StreamView(BufferView Front, double OutputQueueMs, ChainView? Chain);

/// <summary>
/// The chain of the playing track
/// </summary>
/// <param name="Running">The chain runs</param>
/// <param name="Speed">Seconds of audio produced per second of processing</param>
/// <param name="ClippedLive">SoX's running total of clipped samples, rounded to three digits</param>
/// <param name="Clips">The exact counts, per source</param>
internal sealed record ChainView(bool Running, double? Speed, ulong? ClippedLive, List<Clip> Clips);

/// <summary>
/// Live measurements of a stream, read by the signal path: how much its buffers hold, how fast the SoX chain runs
/// and what it clips in each track. Shared by its epochs and the actor.
/// </summary>
internal sealed class StreamMeters
{
    #region Constants

    /// <summary>
    /// Tracks whose chain measurements are kept: the playing one and the ones the chains have already reached
    /// </summary>
    private const int KeptChains = 8;

    /// <summary>
    /// Audio a speed measurement spans before its older half is forgotten
    /// </summary>
    private const double SpeedWindowSeconds = 20.0;

    #endregion

    #region Fields

    /// <summary>
    /// The front of the stream
    /// </summary>
    private readonly FrontBuffer _buffer;

    /// <summary>
    /// The chain measured in each track, oldest first
    /// </summary>
    private readonly List<TrackChain> _chains = [];

    /// <summary>
    /// Guards <see cref="_chains"/> and the meters it holds
    /// </summary>
    private readonly Lock _chainsGate = new Lock();

    /// <summary>
    /// Guards <see cref="_audioRead"/> and <see cref="_audioWritten"/>
    /// </summary>
    private readonly Lock _chainAudio = new Lock();

    /// <summary>
    /// Seconds of audio the running chain has read from the front
    /// </summary>
    private double _audioRead;

    /// <summary>
    /// Seconds of audio the running chain has written out
    /// </summary>
    private double _audioWritten;

    /// <summary>
    /// Output units the delivery holds and the player has not taken
    /// </summary>
    private ulong _queuedUnits;

    /// <summary>
    /// Output units per second of the playing epoch
    /// </summary>
    private ulong _outputRate;

    /// <summary>
    /// The track the player is playing
    /// </summary>
    private ulong _playing;

    #endregion

    #region Constructor

    /// <summary>
    /// The measurements of the stream that <paramref name="buffer"/> holds, which starts with <paramref name="firstTrack"/>
    /// </summary>
    /// <param name="buffer">The front of the stream</param>
    /// <param name="firstTrack">The track the stream starts with</param>
    /// <param name="waveforms">Whether the stream measures the envelope of its tracks</param>
    public StreamMeters(FrontBuffer buffer, ulong firstTrack, Func<bool> waveforms)
    {
        this._buffer = buffer;
        this._playing = firstTrack;
        this.Waveform = new WaveformMeter(buffer.Front, waveforms);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The player has started playing <paramref name="trackId"/>
    /// </summary>
    /// <param name="trackId">The playing track</param>
    public void SetPlaying(ulong trackId) => Volatile.Write(ref this._playing, trackId);

    /// <summary>
    /// The player has played <paramref name="milliseconds"/> of the track it plays, and plays on when
    /// <paramref name="running"/>
    /// </summary>
    /// <param name="milliseconds">The milliseconds played</param>
    /// <param name="running">The output plays</param>
    public void Hear(uint milliseconds, bool running) => this.Waveform.Hear(Volatile.Read(ref this._playing), milliseconds, running);

    /// <summary>
    /// The output the delivery holds, at <paramref name="rate"/> units per second
    /// </summary>
    /// <param name="units">Output units the delivery holds and the player has not taken</param>
    /// <param name="rate">Output units per second of the playing epoch</param>
    public void SetQueued(ulong units, ulong rate)
    {
        Volatile.Write(ref this._queuedUnits, units);
        Volatile.Write(ref this._outputRate, rate);
    }

    /// <summary>
    /// A new chain starts in <paramref name="trackId"/>, or in a track already played past, whose measurements go to
    /// the playing one
    /// </summary>
    /// <param name="trackId">The track the chain starts in; <see langword="null"/> when it has been played past</param>
    /// <returns>The probe the chain reports to</returns>
    public ChainProbe StartChain(ulong? trackId)
    {
        ulong measured = trackId ?? Volatile.Read(ref this._playing);
        this.Reset(measured);
        lock (this._chainAudio)
        {
            this._audioRead = 0;
            this._audioWritten = 0;
        }
        return new ChainProbe(this, measured);
    }

    /// <summary>
    /// Seconds the running chain takes to process what it has read and not written yet, the end that closing its
    /// input flushes: at the speed last measured in the stream, or in real time before any
    /// </summary>
    /// <returns>The seconds of processing still ahead</returns>
    public double ChainFlushSeconds()
    {
        double read;
        double written;
        lock (this._chainAudio)
        {
            read = this._audioRead;
            written = this._audioWritten;
        }
        double speed = 1.0;
        lock (this._chainsGate)
        {
            for (int index = this._chains.Count - 1; index >= 0; index--)
            {
                if (this._chains[index].Meter.Speed is double measured)
                {
                    speed = measured;
                    break;
                }
            }
        }
        return Math.Max(read - written, 0.0) / speed;
    }

    /// <summary>
    /// What the signal path shows of the stream now
    /// </summary>
    /// <returns>The buffers and the chain of the playing track</returns>
    public StreamView View()
    {
        Front front = this._buffer.Front;
        FrontAhead ahead = this._buffer.ReadAhead();
        ulong rate = Volatile.Read(ref this._outputRate);
        ulong playing = Volatile.Read(ref this._playing);
        ChainView? chain = null;
        lock (this._chainsGate)
        {
            if (this.Find(playing) is ChainMeter meter)
                chain = new ChainView(meter.Running, meter.Speed, meter.LiveClips, [.. meter.Clips]);
        }
        return new StreamView(
            new BufferView(front.Units(ahead.Held) * 1000.0 / front.Rate, front.Units(ahead.Capacity) * 1000.0 / front.Rate),
            rate == 0 ? 0.0 : Volatile.Read(ref this._queuedUnits) * 1000.0 / rate,
            chain);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The envelope of the tracks of the stream
    /// </summary>
    public WaveformMeter Waveform { get; }

    #endregion

    #region Internal methods

    /// <summary>
    /// The chain reaches <paramref name="trackId"/>: what an earlier chain measured in the same track no longer applies
    /// </summary>
    /// <param name="trackId">The track reached</param>
    internal void Reset(ulong trackId)
    {
        lock (this._chainsGate)
        {
            this._chains.RemoveAll(chain => chain.TrackId == trackId);
            if (this._chains.Count == KeptChains)
                this._chains.RemoveAt(0);
            this._chains.Add(new TrackChain(trackId, new ChainMeter { Running = true, LiveClips = 0 }));
        }
    }

    /// <summary>
    /// The chain of <paramref name="trackId"/> stops running
    /// </summary>
    /// <param name="trackId">The track</param>
    internal void Stop(ulong trackId)
    {
        lock (this._chainsGate)
        {
            if (this.Find(trackId) is ChainMeter meter)
                meter.Running = false;
        }
    }

    /// <summary>
    /// The chain read <paramref name="seconds"/> more of audio from the front
    /// </summary>
    /// <param name="seconds">Seconds of audio read</param>
    internal void Read(double seconds)
    {
        lock (this._chainAudio)
        {
            this._audioRead += seconds;
        }
    }

    /// <summary>
    /// The chain wrote <paramref name="seconds"/> more of audio
    /// </summary>
    /// <param name="seconds">Seconds of audio written</param>
    internal void Written(double seconds)
    {
        lock (this._chainAudio)
        {
            this._audioWritten += seconds;
        }
    }

    /// <summary>
    /// The chain of <paramref name="trackId"/> produced <paramref name="seconds"/> of output in <paramref name="waited"/> seconds
    /// </summary>
    /// <param name="trackId">The track</param>
    /// <param name="seconds">Seconds of output produced</param>
    /// <param name="waited">Seconds the server waited for it</param>
    internal void Produced(ulong trackId, double seconds, double waited)
    {
        lock (this._chainsGate)
        {
            if (this.Find(trackId) is not ChainMeter meter)
                return;
            meter.Produced += seconds;
            meter.Waited += waited;
            if (meter.Produced > SpeedWindowSeconds)
            {
                meter.Produced /= 2.0;
                meter.Waited /= 2.0;
            }
        }
    }

    /// <summary>
    /// SoX's running total of clipped samples in <paramref name="trackId"/>
    /// </summary>
    /// <param name="trackId">The track</param>
    /// <param name="clipped">The clipped samples, unless the progress line is too long to show them</param>
    internal void LiveClips(ulong trackId, ulong? clipped)
    {
        lock (this._chainsGate)
        {
            if (this.Find(trackId) is ChainMeter meter)
                meter.LiveClips = clipped;
        }
    }

    /// <summary>
    /// The chain has ended in <paramref name="trackId"/>; <paramref name="clips"/> are its exact counts there, when known
    /// </summary>
    /// <param name="trackId">The track</param>
    /// <param name="clips">The exact counts, per source</param>
    internal void Finish(ulong trackId, List<Clip>? clips)
    {
        lock (this._chainsGate)
        {
            if (this.Find(trackId) is not ChainMeter meter)
                return;
            meter.Running = false;
            if (clips is not null)
                meter.Clips.AddRange(clips);
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The meter of <paramref name="trackId"/>; under the lock of the chains
    /// </summary>
    /// <param name="trackId">The track</param>
    /// <returns>The meter, or <see langword="null"/> when none is kept for the track</returns>
    private ChainMeter? Find(ulong trackId)
    {
        foreach (TrackChain chain in this._chains)
        {
            if (chain.TrackId == trackId)
                return chain.Meter;
        }
        return null;
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// The chain, as measured in one track so far
    /// </summary>
    private sealed class ChainMeter
    {
        /// <summary>
        /// The chain runs in the track
        /// </summary>
        public bool Running { get; set; }

        /// <summary>
        /// Seconds of output produced while the server waited for the chain
        /// </summary>
        public double Produced { get; set; }

        /// <summary>
        /// Seconds the server waited for <see cref="Produced"/>
        /// </summary>
        public double Waited { get; set; }

        /// <summary>
        /// Seconds of output produced per second waited; <see langword="null"/> before the first output the server
        /// waited for
        /// </summary>
        public double? Speed => this.Produced > 0.0 && this.Waited > 0.0 ? this.Produced / this.Waited : null;

        /// <summary>
        /// What the running total SoX shows grew by in the track, unless its progress line is too long to show it
        /// </summary>
        public ulong? LiveClips { get; set; }

        /// <summary>
        /// The exact counts, per source, that SoX prints when the chain ends, for a track the chain read from its
        /// first unit read to its end
        /// </summary>
        public List<Clip> Clips { get; } = [];
    }

    /// <summary>
    /// The chain measured in one track
    /// </summary>
    /// <param name="TrackId">The track</param>
    /// <param name="Meter">The chain, as measured there</param>
    private sealed record TrackChain(ulong TrackId, ChainMeter Meter);

    #endregion
}

/// <summary>
/// The measurements of the chain of an epoch, in the track it reads. Safe to share between tasks.
/// </summary>
internal sealed class ChainProbe
{
    #region Fields

    /// <summary>
    /// The measurements of the stream
    /// </summary>
    private readonly StreamMeters _meters;

    /// <summary>
    /// Guards the track and the running totals
    /// </summary>
    private readonly Lock _reading = new Lock();

    /// <summary>
    /// The track the chain reads
    /// </summary>
    private ulong _trackId;

    /// <summary>
    /// The chain started in this track
    /// </summary>
    private bool _first = true;

    /// <summary>
    /// SoX's running total of clipped samples when the chain reached the track; unknown while its progress line does
    /// not show it
    /// </summary>
    private ulong? _base = 0;

    /// <summary>
    /// The last running total SoX showed
    /// </summary>
    private ulong? _total = 0;

    #endregion

    #region Constructor

    /// <summary>
    /// The probe of a chain that starts in <paramref name="trackId"/>
    /// </summary>
    /// <param name="meters">The measurements of the stream</param>
    /// <param name="trackId">The track the chain starts in</param>
    public ChainProbe(StreamMeters meters, ulong trackId)
    {
        this._meters = meters;
        this._trackId = trackId;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The chain reads <paramref name="trackId"/> from here on: the clips SoX counts from now belong to it
    /// </summary>
    /// <param name="trackId">The track reached</param>
    public void NextTrack(ulong trackId)
    {
        lock (this._reading)
        {
            this._meters.Stop(this._trackId);
            this._meters.Reset(trackId);
            this._trackId = trackId;
            this._first = false;
            this._base = this._total;
        }
    }

    /// <summary>
    /// The chain has read <paramref name="seconds"/> of audio from the front
    /// </summary>
    /// <param name="seconds">Seconds of audio read</param>
    public void Read(double seconds) => this._meters.Read(seconds);

    /// <summary>
    /// The chain has written <paramref name="seconds"/> of audio
    /// </summary>
    /// <param name="seconds">Seconds of audio written</param>
    public void Written(double seconds) => this._meters.Written(seconds);

    /// <summary>
    /// The chain produced <paramref name="seconds"/> of output while the server waited <paramref name="waited"/> for it
    /// </summary>
    /// <param name="seconds">Seconds of output produced</param>
    /// <param name="waited">The time the server waited for it</param>
    public void Produced(double seconds, TimeSpan waited)
    {
        ulong trackId;
        lock (this._reading)
        {
            trackId = this._trackId;
        }
        this._meters.Produced(trackId, seconds, waited.TotalSeconds);
    }

    /// <summary>
    /// The running total of clipped samples SoX shows, <see langword="null"/> when its progress line is too long to show it
    /// </summary>
    /// <param name="samples">The running total, if shown</param>
    public void LiveClips(ulong? samples)
    {
        lock (this._reading)
        {
            this._total = samples;
            ulong? clipped = null;
            if (samples is ulong total && this._base is ulong start)
                clipped = total > start ? total - start : 0;
            this._meters.LiveClips(this._trackId, clipped);
        }
    }

    /// <summary>
    /// The chain has ended, with the exact counts SoX printed: they are the track's own when the chain read no other track
    /// </summary>
    /// <param name="clips">The exact counts, per source</param>
    public void Finish(List<Clip> clips)
    {
        lock (this._reading)
        {
            this._meters.Finish(this._trackId, this._first ? clips : null);
        }
    }

    #endregion
}
