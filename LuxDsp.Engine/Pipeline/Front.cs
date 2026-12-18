// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Media;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading.Channels;

namespace LuxDsp.Engine.Pipeline;

/// <summary>
/// The data of a stream before its chain: the sources of its tracks one after the other, as stereo float 64 at the
/// source rate written by SoX, or as the DSD bitstream, with the start and the end of every track marked where they
/// fall
/// </summary>
internal abstract record Front
{
    #region Constants

    /// <summary>
    /// Bytes of a stereo float 64 frame
    /// </summary>
    internal const int PcmFrameBytes = 16;

    #endregion

    #region Constructor

    /// <summary>
    /// Only the nested fronts derive from it
    /// </summary>
    private Front()
    {
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Bytes that hold <paramref name="units"/>
    /// </summary>
    /// <param name="units">Front units</param>
    /// <returns>The bytes</returns>
    public ulong Bytes(ulong units) => this is Dsd ? units / 4 : units * PcmFrameBytes;

    /// <summary>
    /// Units held in <paramref name="bytes"/>
    /// </summary>
    /// <param name="bytes">Front bytes</param>
    /// <returns>The whole units</returns>
    public ulong Units(ulong bytes) => this is Dsd ? bytes * 4 : bytes / PcmFrameBytes;

    #endregion

    #region Properties

    /// <summary>
    /// Units per second
    /// </summary>
    public uint Rate => this switch
    {
        Pcm pcm => pcm.RateHz,
        Dsd dsd => dsd.BitRateHz,
        _ => throw new InvalidOperationException("unknown front"),
    };

    /// <summary>
    /// Units every read and every start lies on
    /// </summary>
    public ulong Granule => this is Dsd ? 8UL : 1UL;

    /// <summary>
    /// Bytes of the smallest whole read: one granule
    /// </summary>
    public ulong FrameBytes => this.Bytes(this.Granule);

    #endregion

    #region Nested classes

    /// <summary>
    /// Interleaved stereo float 64, little endian; one unit is one frame of 16 bytes
    /// </summary>
    /// <param name="RateHz">The source rate</param>
    public sealed record Pcm(uint RateHz) : Front;

    /// <summary>
    /// Stereo DSD, one byte per channel interleaved, most significant bit first; one unit is one bit per channel
    /// </summary>
    /// <param name="BitRateHz">The DSD bit rate</param>
    public sealed record Dsd(uint BitRateHz) : Front;

    #endregion
}

/// <summary>
/// Where a track reads its audio from
/// </summary>
internal abstract record TrackInput
{
    #region Constructor

    /// <summary>
    /// Only the nested inputs derive from it
    /// </summary>
    private TrackInput()
    {
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A PCM source that SoX reads
    /// </summary>
    /// <param name="Decoder">The SoX child that decodes it</param>
    public sealed record Pcm(Decoder Decoder) : TrackInput;

    /// <summary>
    /// A DSF or DFF source, read as a DSD bitstream
    /// </summary>
    /// <param name="Reader">The reader of the source</param>
    /// <param name="BitRateHz">The DSD bit rate</param>
    public sealed record Dsd(DsdReader Reader, uint BitRateHz) : TrackInput;

    #endregion
}

/// <summary>
/// A track ready to feed a front, with its source open. A track that no stream takes must end in
/// <see cref="ShutdownAsync"/>.
/// </summary>
internal sealed class PreparedTrack
{
    #region Constructor

    /// <summary>
    /// A track ready to feed a front
    /// </summary>
    /// <param name="trackId">The track</param>
    /// <param name="input">Where it reads its audio from</param>
    /// <param name="metadataTask">Reads the stream metadata of the source, when it sends any</param>
    public PreparedTrack(ulong trackId, TrackInput input, JoinHandle? metadataTask)
    {
        this.TrackId = trackId;
        this.Input = input;
        this.MetadataTask = metadataTask;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The front this track feeds
    /// </summary>
    /// <returns>The front of its input</returns>
    public Front Front() => this.Input switch
    {
        TrackInput.Pcm pcm => new Front.Pcm(pcm.Decoder.Rate),
        TrackInput.Dsd dsd => new Front.Dsd(dsd.BitRateHz),
        _ => throw new InvalidOperationException("unknown track input"),
    };

    /// <summary>
    /// Closes the source without reading it further
    /// </summary>
    public async Task ShutdownAsync()
    {
        switch (this.Input)
        {
            case TrackInput.Pcm pcm:
                try
                {
                    await pcm.Decoder.FinishAsync(true);
                }
                catch (InvalidOperationException)
                {
                    // The track is discarded: how its decoder ended does not matter
                }
                break;
            case TrackInput.Dsd dsd:
                // The closed source closes the metadata channel: the task ends by itself
                dsd.Reader.Dispose();
                break;
        }
        await JoinMetadataTaskAsync(this.MetadataTask);
    }

    /// <summary>
    /// Waits for a metadata task within the cleanup budget, aborting it past that
    /// </summary>
    /// <param name="task">The metadata task, if the track has one</param>
    public static async Task JoinMetadataTaskAsync(JoinHandle? task)
    {
        if (task is not null)
            await PipelineProcess.JoinWithinAsync(task, PipelineProcess.ProcessCleanupBudget);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The track
    /// </summary>
    public ulong TrackId { get; }

    /// <summary>
    /// Where it reads its audio from
    /// </summary>
    public TrackInput Input { get; }

    /// <summary>
    /// Reads the stream metadata of the source, when it sends any
    /// </summary>
    public JoinHandle? MetadataTask { get; }

    #endregion
}

/// <summary>
/// What the reader of the front meets next
/// </summary>
internal enum FrontReadKind
{
    /// <summary>
    /// Whole frames up to the next mark
    /// </summary>
    Data,

    /// <summary>
    /// A track starts here
    /// </summary>
    Start,

    /// <summary>
    /// The track being read ends here
    /// </summary>
    End,

    /// <summary>
    /// The front has been read to its end, or up to a failed source
    /// </summary>
    Finished,
}

/// <summary>
/// What the reader of the front met
/// </summary>
/// <param name="Kind">What it is</param>
/// <param name="Bytes">For <see cref="FrontReadKind.Data"/>, the bytes read into the caller's buffer</param>
/// <param name="Waited">The reader had to wait for the feeder</param>
internal readonly record struct FrontRead(FrontReadKind Kind, int Bytes, bool Waited);

/// <summary>
/// The stream buffer as a player reports it, in bytes of the source
/// </summary>
/// <param name="Size">The size of the buffer</param>
/// <param name="Fullness">The bytes it holds</param>
internal readonly record struct StreamBufferLevel(uint Size, uint Fullness);

/// <summary>
/// The bytes the feeder holds ahead of the reader, and the most it holds
/// </summary>
/// <param name="Held">The bytes held ahead of the reader</param>
/// <param name="Capacity">The most it holds ahead</param>
internal sealed record FrontAhead(ulong Held, ulong Capacity);

/// <summary>
/// A track boundary in the front
/// </summary>
internal enum Mark
{
    /// <summary>
    /// A track starts
    /// </summary>
    Start,

    /// <summary>
    /// A track ends
    /// </summary>
    End,
}

/// <summary>
/// The front data shared by the feeder and the epoch that reads it: a ring of bytes from the oldest kept to the
/// newest fed, read into the caller's buffer. One task feeds it and one reads it at a time.
/// </summary>
internal sealed class FrontBuffer
{
    #region Constants

    /// <summary>
    /// The least stream buffer size reported to the source, and the size with no stream: LMS takes 4000 bytes off it
    /// for its rebuffering threshold and divides by it
    /// </summary>
    public const uint MinStreamBufferBytes = 64 * 1024;

    /// <summary>
    /// History kept behind the reader, so that a new chain can start again from a sample already read
    /// </summary>
    private const ulong HistoryBytes = 64 * 1024 * 1024;

    /// <summary>
    /// Data the feeder may prepare ahead of the reader
    /// </summary>
    private const ulong AheadBytes = 1024 * 1024;

    /// <summary>
    /// The most the ring holds: the history, the read-ahead and one push past it
    /// </summary>
    private const int RingLimit = (int)(HistoryBytes + AheadBytes) + PipelineFormat.ReadBytes;

    #endregion

    #region Fields

    /// <summary>
    /// Guards the ring, the reader position, the marks and the source counts
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// Wakes the reader: data, a mark, the end or a seek
    /// </summary>
    private readonly Notify _changed = new Notify();

    /// <summary>
    /// Wakes the feeder: the reader has moved
    /// </summary>
    private readonly Notify _readerMoved = new Notify();

    /// <summary>
    /// Track starts and ends at their front unit, in order
    /// </summary>
    private readonly List<MarkAt> _marks = [];

    /// <summary>
    /// The bytes held, from <see cref="_head"/> on, wrapping at the end
    /// </summary>
    private byte[] _ring = [];

    /// <summary>
    /// Index in <see cref="_ring"/> of the byte at <see cref="_start"/>
    /// </summary>
    private int _head;

    /// <summary>
    /// Bytes held
    /// </summary>
    private int _count;

    /// <summary>
    /// Absolute byte offset of the oldest byte held
    /// </summary>
    private ulong _start;

    /// <summary>
    /// Where the reader is, in bytes
    /// </summary>
    private ulong _read;

    /// <summary>
    /// Sequence number of the first of <see cref="_marks"/>
    /// </summary>
    private ulong _marksBase;

    /// <summary>
    /// Sequence number of the next mark the reader meets
    /// </summary>
    private ulong _nextMark;

    /// <summary>
    /// The feeder has produced the whole front
    /// </summary>
    private bool _ended;

    /// <summary>
    /// Source bytes received by the track being fed
    /// </summary>
    private ulong _sourceBytes;

    /// <summary>
    /// Front bytes produced by the track being fed: with <see cref="_sourceBytes"/>, what the front holds in source bytes
    /// </summary>
    private ulong _frontBytes;

    #endregion

    #region Constructor

    /// <summary>
    /// An empty buffer of <paramref name="front"/>
    /// </summary>
    /// <param name="front">The data it holds</param>
    public FrontBuffer(Front front)
    {
        this.Front = front;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Appends <paramref name="bytes"/> once the reader is less than the read-ahead behind, dropping the history older
    /// than it keeps
    /// </summary>
    /// <param name="bytes">The front bytes to append</param>
    /// <param name="cancel">Ends the wait for the reader</param>
    /// <exception cref="InvalidOperationException"><paramref name="cancel"/> was cancelled</exception>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    public async ValueTask PushAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancel)
    {
        while (true)
        {
            ulong seen = this._readerMoved.Version;
            bool pushed = false;
            lock (this._gate)
            {
                if (this.End - this._read < AheadBytes)
                {
                    ulong keepFrom = Math.Max(this._read > HistoryBytes ? this._read - HistoryBytes : 0, this._start);
                    int stale = (int)(keepFrom - this._start);
                    this._head = this._ring.Length == 0 ? 0 : (this._head + stale) % this._ring.Length;
                    this._count -= stale;
                    this._start = keepFrom;
                    this.Append(bytes.Span);
                    ulong oldest = this.Front.Units(keepFrom);
                    while (this._marks.Count > 0 && this._marks[0].Unit < oldest)
                    {
                        this._marks.RemoveAt(0);
                        this._marksBase++;
                    }
                    pushed = true;
                }
            }
            if (pushed)
            {
                this._changed.NotifyWaiters();
                return;
            }
            if (!await this._readerMoved.WaitAsync(seen, cancel))
                throw new InvalidOperationException("stream feeder cancelled");
        }
    }

    /// <summary>
    /// Marks a track boundary at front unit <paramref name="unit"/>
    /// </summary>
    /// <param name="unit">The front unit of the boundary</param>
    /// <param name="mark">The boundary</param>
    public void Mark(ulong unit, Mark mark)
    {
        lock (this._gate)
        {
            this._marks.Add(new MarkAt(unit, mark));
        }
        this._changed.NotifyWaiters();
    }

    /// <summary>
    /// The feeder has produced the whole front
    /// </summary>
    public void Close()
    {
        lock (this._gate)
        {
            this._ended = true;
        }
        this._changed.NotifyWaiters();
    }

    /// <summary>
    /// The source bytes received and the front bytes produced by the track being fed
    /// </summary>
    /// <param name="sourceBytes">The source bytes received</param>
    /// <param name="frontBytes">The front bytes produced</param>
    public void RecordSource(ulong sourceBytes, ulong frontBytes)
    {
        lock (this._gate)
        {
            this._sourceBytes = sourceBytes;
            this._frontBytes = frontBytes;
        }
    }

    /// <summary>
    /// The size and the fullness of the read-ahead, in bytes of the source of the track being fed, as a player
    /// reports its stream buffer: LMS compares the fullness with thresholds in source bytes and with the size
    /// </summary>
    /// <returns>The size and the fullness, in source bytes</returns>
    public StreamBufferLevel StreamBuffer()
    {
        lock (this._gate)
        {
            ulong ahead = Math.Min(this.End - this._read, AheadBytes);
            UInt128 scaled = this._frontBytes > 0 ? (UInt128)AheadBytes * this._sourceBytes / this._frontBytes : AheadBytes;
            uint size = Math.Max(scaled > uint.MaxValue ? uint.MaxValue : (uint)scaled, MinStreamBufferBytes);
            // Rounded up: a fullness of zero tells LMS that nothing is left
            ulong fullness = (size * ahead + AheadBytes - 1) / AheadBytes;
            return new StreamBufferLevel(size, fullness > uint.MaxValue ? size : (uint)fullness);
        }
    }

    /// <summary>
    /// The bytes the feeder holds ahead of the reader, and the most it holds
    /// </summary>
    /// <returns>The bytes held ahead and the capacity</returns>
    public FrontAhead ReadAhead()
    {
        lock (this._gate)
        {
            return new FrontAhead(Math.Min(this.End - this._read, AheadBytes), AheadBytes);
        }
    }

    /// <summary>
    /// Moves the reader to <paramref name="unit"/>, or to the oldest unit still held if that one is gone
    /// </summary>
    /// <param name="unit">The front unit to read from</param>
    /// <returns>The front unit the reader stands at</returns>
    public ulong Seek(ulong unit)
    {
        lock (this._gate)
        {
            ulong granule = this.Front.Granule;
            ulong oldest = (this.Front.Units(this._start) + granule - 1) / granule * granule;
            unit = Math.Min(Math.Max(unit, oldest), this.Front.Units(this.End));
            this._read = this.Front.Bytes(unit);
            // The reader starting at a track start meets that start, not the end of the track before
            int skipped = 0;
            while (skipped < this._marks.Count
                   && (this._marks[skipped].Unit < unit || (this._marks[skipped].Unit == unit && this._marks[skipped].Mark == Pipeline.Mark.End)))
            {
                skipped++;
            }
            this._nextMark = this._marksBase + (ulong)skipped;
        }
        this._changed.NotifyWaiters();
        this._readerMoved.NotifyWaiters();
        return unit;
    }

    /// <summary>
    /// The next mark at the reader position, or the next whole frames up to the next mark, read into
    /// <paramref name="destination"/>, at most its length
    /// </summary>
    /// <param name="destination">Where the frames go</param>
    /// <returns>What the reader met, or <see langword="null"/> when it has to wait for the feeder</returns>
    public FrontRead? TryRead(Span<byte> destination)
    {
        ulong frame = this.Front.FrameBytes;
        int available;
        lock (this._gate)
        {
            ulong limit = this.End;
            if (this._nextMark >= this._marksBase && this._nextMark - this._marksBase < (ulong)this._marks.Count)
            {
                MarkAt next = this._marks[(int)(this._nextMark - this._marksBase)];
                if (this.Front.Bytes(next.Unit) <= this._read)
                {
                    this._nextMark++;
                    return new FrontRead(next.Mark == Pipeline.Mark.Start ? FrontReadKind.Start : FrontReadKind.End, 0, false);
                }
                limit = this.Front.Bytes(next.Unit);
            }
            available = (int)(Math.Min(Math.Min(limit, this.End) - this._read, (ulong)destination.Length) / frame * frame);
            // What a failed source fed before failing plays: the feeder reports the failure
            if (available == 0)
                return this._ended ? new FrontRead(FrontReadKind.Finished, 0, false) : null;
            this.CopyOut((int)(this._read - this._start), destination.Slice(0, available));
            this._read += (ulong)available;
        }
        this._readerMoved.NotifyWaiters();
        return new FrontRead(FrontReadKind.Data, available, false);
    }

    /// <summary>
    /// The next mark at the reader position, or the next whole frames up to the next mark, read into
    /// <paramref name="destination"/>, at most its length, waiting for the feeder when nothing is there yet
    /// </summary>
    /// <param name="destination">Where the frames go</param>
    /// <param name="cancel">Ends the wait for the feeder</param>
    /// <returns>What the reader met, and whether it had to wait</returns>
    /// <exception cref="InvalidOperationException"><paramref name="cancel"/> was cancelled</exception>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<FrontRead> ReadAsync(Memory<byte> destination, CancellationToken cancel)
    {
        bool waited = false;
        while (true)
        {
            ulong seen = this._changed.Version;
            if (this.TryRead(destination.Span) is FrontRead read)
                return read with { Waited = waited };
            waited = true;
            if (!await this._changed.WaitAsync(seen, cancel))
                throw new InvalidOperationException("stream reader cancelled");
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Writes <paramref name="bytes"/> after the bytes held, growing the ring when they do not fit; under the lock
    /// </summary>
    /// <param name="bytes">The bytes to write</param>
    private void Append(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return;
        if (this._count + bytes.Length > this._ring.Length)
        {
            byte[] grown = new byte[Math.Max(this._count + bytes.Length, Math.Min(Math.Max(this._ring.Length * 2, (int)AheadBytes * 2), RingLimit))];
            this.CopyOut(0, grown.AsSpan(0, this._count));
            this._ring = grown;
            this._head = 0;
        }
        int tail = (this._head + this._count) % this._ring.Length;
        int first = Math.Min(bytes.Length, this._ring.Length - tail);
        bytes.Slice(0, first).CopyTo(this._ring.AsSpan(tail));
        bytes.Slice(first).CopyTo(this._ring);
        this._count += bytes.Length;
    }

    /// <summary>
    /// Copies the bytes held from <paramref name="offset"/> on into <paramref name="destination"/>; under the lock
    /// </summary>
    /// <param name="offset">Bytes from the oldest byte held</param>
    /// <param name="destination">Where the bytes go, as many as it holds</param>
    private void CopyOut(int offset, Span<byte> destination)
    {
        if (destination.IsEmpty)
            return;
        int from = (this._head + offset) % this._ring.Length;
        int first = Math.Min(destination.Length, this._ring.Length - from);
        this._ring.AsSpan(from, first).CopyTo(destination);
        this._ring.AsSpan(0, destination.Length - first).CopyTo(destination.Slice(first));
    }

    #endregion

    #region Properties

    /// <summary>
    /// The data it holds
    /// </summary>
    public Front Front { get; }

    /// <summary>
    /// Whether the whole front has been produced
    /// </summary>
    public bool Ended
    {
        get
        {
            lock (this._gate)
            {
                return this._ended;
            }
        }
    }

    /// <summary>
    /// The front unit the reader stands at
    /// </summary>
    public ulong Position
    {
        get
        {
            lock (this._gate)
            {
                return this.Front.Units(this._read);
            }
        }
    }

    /// <summary>
    /// Absolute byte offset past the newest byte held; under the lock
    /// </summary>
    private ulong End => this._start + (ulong)this._count;

    #endregion

    #region Nested classes

    /// <summary>
    /// A track boundary at its front unit
    /// </summary>
    /// <param name="Unit">The front unit</param>
    /// <param name="Mark">The boundary</param>
    private readonly record struct MarkAt(ulong Unit, Mark Mark);

    #endregion
}

/// <summary>
/// What the stream asks of the feeder
/// </summary>
internal abstract record FeedCommand
{
    #region Constructor

    /// <summary>
    /// Only the nested commands derive from it
    /// </summary>
    private FeedCommand()
    {
    }

    #endregion

    #region Properties

    /// <summary>
    /// No track follows the current one
    /// </summary>
    public static FeedCommand Finish { get; } = new FinishCommand();

    #endregion

    #region Nested classes

    /// <summary>
    /// The next track to feed once the current one ends
    /// </summary>
    /// <param name="Track">The track</param>
    public sealed record Enqueue(PreparedTrack Track) : FeedCommand;

    /// <summary>
    /// The command behind <see cref="Finish"/>
    /// </summary>
    private sealed record FinishCommand : FeedCommand;

    #endregion
}

/// <summary>
/// Reads the sources of the tracks in turn into the front buffer
/// </summary>
internal sealed class Feeder
{
    #region Fields

    /// <summary>
    /// The front it feeds
    /// </summary>
    private readonly FrontBuffer _buffer;

    /// <summary>
    /// Where it records the tracks
    /// </summary>
    private readonly Timeline _timeline;

    /// <summary>
    /// Where it measures the envelope of the tracks
    /// </summary>
    private readonly WaveformMeter _waveform;

    /// <summary>
    /// What the stream asks of it
    /// </summary>
    private readonly ChannelReader<FeedCommand> _commands;

    /// <summary>
    /// The handle of the stream, whose feed the feeder closes when it ends
    /// </summary>
    private readonly StreamHandle _stream;

    /// <summary>
    /// What it reports to the stream; the feeder completes it when it ends
    /// </summary>
    private readonly ChannelWriter<StreamEvent> _events;

    /// <summary>
    /// Stops the feeder
    /// </summary>
    private readonly CancellationToken _cancel;

    /// <summary>
    /// The track being read
    /// </summary>
    private Cursor? _current;

    /// <summary>
    /// The track that follows it
    /// </summary>
    private Cursor? _next;

    /// <summary>
    /// No track follows the current one
    /// </summary>
    private bool _finishRequested;

    #endregion

    #region Constructor

    /// <summary>
    /// A feeder of <paramref name="buffer"/>
    /// </summary>
    /// <param name="buffer">The front it feeds</param>
    /// <param name="timeline">Where it records the tracks</param>
    /// <param name="waveform">Where it measures the envelope of the tracks</param>
    /// <param name="commands">What the stream asks of it</param>
    /// <param name="stream">The handle of the stream, whose feed the feeder closes when it ends</param>
    /// <param name="events">What it reports to the stream; the feeder completes it when it ends</param>
    /// <param name="cancel">Stops the feeder</param>
    public Feeder(
        FrontBuffer buffer,
        Timeline timeline,
        WaveformMeter waveform,
        ChannelReader<FeedCommand> commands,
        StreamHandle stream,
        ChannelWriter<StreamEvent> events,
        CancellationToken cancel)
    {
        this._buffer = buffer;
        this._timeline = timeline;
        this._waveform = waveform;
        this._commands = commands;
        this._stream = stream;
        this._events = events;
        this._cancel = cancel;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Feeds <paramref name="first"/> and the tracks enqueued after it, until a track ends with no successor and the
    /// stream is finished
    /// </summary>
    /// <param name="first">The track the stream starts with</param>
    /// <returns>The bytes read from the sources</returns>
    public async Task<ulong> RunAsync(PreparedTrack first)
    {
        this._buffer.Mark(0, Mark.Start);
        this._current = new Cursor(first, this._cancel);
        ulong total = 0;
        ExceptionDispatchInfo? failure = null;
        try
        {
            this._timeline.Start(first.TrackId, 0);
            this._waveform.Start(first.TrackId);
            total = await this.FeedAsync();
        }
        catch (Exception error)
        {
            failure = ExceptionDispatchInfo.Capture(error);
        }
        this._buffer.Close();
        Cursor?[] cursors = [this._current, this._next];
        foreach (Cursor? cursor in cursors)
        {
            if (cursor is not null)
                await cursor.ShutdownAsync();
        }
        this._stream.CloseFeed();
        while (this._commands.TryRead(out FeedCommand? command))
        {
            if (command is FeedCommand.Enqueue enqueue)
                await enqueue.Track.ShutdownAsync();
        }
        this._events.TryComplete();
        failure?.Throw();
        return total;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Reads the current track into the front, then the next one, until no track follows
    /// </summary>
    /// <returns>The bytes read from the sources</returns>
    private async Task<ulong> FeedAsync()
    {
        Front front = this._buffer.Front;
        ulong sourceTotal = 0;
        ulong frontier = 0;
        while (true)
        {
            while (this._commands.TryRead(out FeedCommand? command))
            {
                await this.AcceptAsync(command, front);
            }
            Cursor current = this._current ?? throw new InvalidOperationException("current stream source");
            SourceRead read = await current.ReadAsync(this._cancel);
            if (!read.Ended)
            {
                if (current.Units > 0)
                    this._timeline.Audio(current.Track.TrackId);
                this._waveform.Measure(read.Data.Span);
                await this._buffer.PushAsync(read.Data, this._cancel);
                this._buffer.RecordSource(current.TransportBytes, front.Bytes(current.Units));
                continue;
            }
            this._current = null;
            ulong trackId = current.Track.TrackId;
            ulong end = frontier + current.Units;
            ulong sourceBytes = await current.FinishAsync();
            sourceTotal += sourceBytes;
            this._timeline.Complete(trackId, end);
            this._waveform.Complete();
            // The end is marked before the next track is known, so the chain delivers the whole track at once
            this._buffer.Mark(end, Mark.End);
            await this.SendAsync(new StreamEvent.SourceComplete(trackId, sourceBytes));
            while (this._next is null && !this._finishRequested)
            {
                FeedCommand command;
                try
                {
                    command = await this._commands.ReadAsync(this._cancel);
                }
                catch (ChannelClosedException)
                {
                    command = FeedCommand.Finish;
                }
                catch (OperationCanceledException)
                {
                    throw new InvalidOperationException("stream feeder cancelled");
                }
                await this.AcceptAsync(command, front);
            }
            if (this._next is not Cursor incoming)
                return sourceTotal;
            // The incoming track is current from here: a failure below shuts it down
            this._current = incoming;
            this._next = null;
            frontier = end;
            this._timeline.Start(incoming.Track.TrackId, frontier);
            this._waveform.Start(incoming.Track.TrackId);
            this._buffer.Mark(frontier, Mark.Start);
            await this.SendAsync(new StreamEvent.Promoted(incoming.Track.TrackId));
            this._finishRequested = false;
        }
    }

    /// <summary>
    /// Takes a command: the next track when the slot is free and fits <paramref name="front"/>, or the finish
    /// </summary>
    /// <param name="command">The command of the stream</param>
    /// <param name="front">The front of the stream</param>
    private async Task AcceptAsync(FeedCommand command, Front front)
    {
        switch (command)
        {
            case FeedCommand.Enqueue enqueue when this._next is null && !this._finishRequested:
                if (enqueue.Track.Front() != front)
                {
                    await enqueue.Track.ShutdownAsync();
                    throw new InvalidOperationException("next track does not fit the stream front");
                }
                this._next = new Cursor(enqueue.Track, this._cancel);
                break;
            case FeedCommand.Enqueue enqueue:
                await enqueue.Track.ShutdownAsync();
                throw new InvalidOperationException("stream next slot is full");
            default:
                this._finishRequested = true;
                break;
        }
    }

    /// <summary>
    /// Reports an event to the stream unless the feeder is cancelled
    /// </summary>
    /// <param name="streamEvent">The event</param>
    private async Task SendAsync(StreamEvent streamEvent)
    {
        try
        {
            await this._events.WriteAsync(streamEvent, this._cancel);
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("stream feeder cancelled");
        }
        catch (ChannelClosedException)
        {
            throw new InvalidOperationException("stream event receiver closed");
        }
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A track being read, with the buffer its reads go into
    /// </summary>
    private sealed class Cursor
    {
        #region Fields

        /// <summary>
        /// Rented once: a DSD read, or a PCM read after an incomplete frame
        /// </summary>
        private readonly byte[] _buffer;

        /// <summary>
        /// Ends a wait of a DSD source on the network when the feeder is cancelled
        /// </summary>
        private readonly CancellationTokenRegistration _abort;

        /// <summary>
        /// Bytes in <see cref="_buffer"/> after the last read
        /// </summary>
        private int _filled;

        /// <summary>
        /// Bytes of <see cref="_buffer"/> the last read returned as whole frames
        /// </summary>
        private int _used;

        #endregion

        #region Constructor

        /// <summary>
        /// A cursor at the start of <paramref name="track"/>; <paramref name="cancel"/> stops its source
        /// </summary>
        /// <param name="track">The track to read</param>
        /// <param name="cancel">Stops its source</param>
        public Cursor(PreparedTrack track, CancellationToken cancel)
        {
            this.Track = track;
            if (track.Input is TrackInput.Dsd dsd)
            {
                this._buffer = ArrayPool<byte>.Shared.Rent(PipelineFormat.ReadBytes);
                this._abort = cancel.UnsafeRegister(static state => ((DsdReader)state!).Abort(), dsd.Reader);
            }
            else
            {
                this._buffer = ArrayPool<byte>.Shared.Rent(PipelineFormat.SourceReadBytes + Front.PcmFrameBytes);
            }
        }

        #endregion

        #region Public methods

        /// <summary>
        /// The next whole frames of the front, valid until the next read
        /// </summary>
        /// <param name="cancel">Stops the read</param>
        /// <returns>The frames read, or the end of the source</returns>
        /// <exception cref="InvalidOperationException">The read was cancelled, or the source ended inside a frame</exception>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        public async ValueTask<SourceRead> ReadAsync(CancellationToken cancel)
        {
            if (this.Track.Input is TrackInput.Dsd dsd)
            {
                DsdRead read;
                try
                {
                    cancel.ThrowIfCancellationRequested();
                    read = await dsd.Reader.ReadAsync(this._buffer.AsMemory(0, PipelineFormat.ReadBytes));
                }
                catch (Exception error)
                {
                    if (!((error is TimeoutException || error is OperationCanceledException) && cancel.IsCancellationRequested))
                        throw;
                    throw new InvalidOperationException("stream source cancelled");
                }
                this.Units += read.Bits;
                return new SourceRead(read.Bytes == 0, this._buffer.AsMemory(0, read.Bytes));
            }
            // The incomplete frame of the last read moves to the start
            int carry = this._filled - this._used;
            this._buffer.AsSpan(this._used, carry).CopyTo(this._buffer);
            int count = await ((TrackInput.Pcm)this.Track.Input).Decoder.ReadAsync(this._buffer.AsMemory(carry, PipelineFormat.SourceReadBytes), cancel);
            if (count == 0)
            {
                if (carry > 0)
                    throw new InvalidOperationException("stream source ended inside a PCM frame");
                this._filled = 0;
                this._used = 0;
                return new SourceRead(true, ReadOnlyMemory<byte>.Empty);
            }
            this._filled = carry + count;
            this._used = this._filled / Front.PcmFrameBytes * Front.PcmFrameBytes;
            this.Units += (ulong)(this._used / Front.PcmFrameBytes);
            return new SourceRead(false, this._buffer.AsMemory(0, this._used));
        }

        /// <summary>
        /// Ends the track read to its end
        /// </summary>
        /// <returns>The bytes received from its source</returns>
        /// <exception cref="InvalidOperationException">The decoder failed</exception>
        public async Task<ulong> FinishAsync()
        {
            this._abort.Dispose();
            ArrayPool<byte>.Shared.Return(this._buffer);
            try
            {
                switch (this.Track.Input)
                {
                    case TrackInput.Pcm pcm:
                        return await pcm.Decoder.FinishAsync(false);
                    case TrackInput.Dsd dsd:
                        ulong bytes = dsd.Reader.TransportBytes;
                        dsd.Reader.Dispose();
                        return bytes;
                    default:
                        return 0;
                }
            }
            finally
            {
                await PreparedTrack.JoinMetadataTaskAsync(this.Track.MetadataTask);
            }
        }

        /// <summary>
        /// Closes the track without reading it further
        /// </summary>
        /// <returns>The shutdown of the track</returns>
        public Task ShutdownAsync()
        {
            this._abort.Dispose();
            ArrayPool<byte>.Shared.Return(this._buffer);
            return this.Track.ShutdownAsync();
        }

        #endregion

        #region Properties

        /// <summary>
        /// The track
        /// </summary>
        public PreparedTrack Track { get; }

        /// <summary>
        /// Front units read so far
        /// </summary>
        public ulong Units { get; private set; }

        /// <summary>
        /// Bytes received from the source so far
        /// </summary>
        public ulong TransportBytes => this.Track.Input switch
        {
            TrackInput.Pcm pcm => pcm.Decoder.TransportBytes,
            TrackInput.Dsd dsd => dsd.Reader.TransportBytes,
            _ => 0,
        };

        #endregion
    }

    /// <summary>
    /// The next whole frames of a source
    /// </summary>
    /// <param name="Ended">The source has ended</param>
    /// <param name="Data">The frames, valid until the next read</param>
    private readonly record struct SourceRead(bool Ended, ReadOnlyMemory<byte> Data);

    #endregion
}
