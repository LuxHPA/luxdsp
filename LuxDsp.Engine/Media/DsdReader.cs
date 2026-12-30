// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Sources;
using LuxHPA.Protocol.Messages;
using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace LuxDsp.Engine.Media;

/// <summary>
/// A DSD stream whose header has been parsed
/// </summary>
/// <param name="Reader">The reader of its payload, which owns the source</param>
/// <param name="Format">The format of the payload it yields</param>
internal sealed record OpenedDsd(DsdReader Reader, AudioFormat Format);

/// <summary>
/// Whole channel frames read from a DSD payload
/// </summary>
/// <param name="Bytes">The bytes written; 0 at the end of the payload</param>
/// <param name="Bits">The bits per channel they hold</param>
internal readonly record struct DsdRead(int Bytes, uint Bits);

/// <summary>
/// Reads the DSD payload of a DSF or DFF stream, whose container header it parses, or of a stream without one: it
/// yields the payload as interleaved stereo bytes, most significant bit first
/// </summary>
/// <remarks>
/// The payload goes into the caller's buffer; the block buffers are rented once and the state machines of the reads
/// come from a pool, so reading the payload does not allocate
/// </remarks>
internal sealed class DsdReader : IDisposable
{
    #region Constants

    /// <summary>
    /// Length field value meaning "unknown", as a live stream writes it
    /// </summary>
    private const ulong Unknown = ulong.MaxValue;

    /// <summary>
    /// Largest DSF block per channel accepted
    /// </summary>
    private const int MaxDsfBlock = 1_048_576;

    /// <summary>
    /// Bytes of the scratch buffer that holds chunk headers and skipped bytes
    /// </summary>
    private const int ScratchBytes = 4096;

    #endregion

    #region Static fields

    /// <summary>
    /// Each byte value with its bits in the opposite order, for files that store the least significant bit first
    /// </summary>
    internal static readonly byte[] Reversed =
        [.. Enumerable.Range(0, 256).Select(value => (byte)(((ulong)value * 0x0202020202UL & 0x010884422010UL) % 1023))];

    #endregion

    #region Fields

    /// <summary>
    /// The source of the track, when the stream comes from the music server
    /// </summary>
    private readonly TrackSource? _source;

    /// <summary>
    /// The standard output of a SoX process, when the stream comes from one
    /// </summary>
    private readonly Stream? _pipe;

    /// <summary>
    /// Stops every read of the pipe
    /// </summary>
    private readonly CancellationToken _cancel;

    /// <summary>
    /// Chunk headers and skipped bytes while the container header is parsed
    /// </summary>
    private byte[]? _scratch = ArrayPool<byte>.Shared.Rent(ScratchBytes);

    /// <summary>
    /// The container is DSF, whose payload is planar; otherwise the payload is interleaved
    /// </summary>
    private bool _dsf;

    /// <summary>
    /// Channels of the payload
    /// </summary>
    private int _channels;

    /// <summary>
    /// DSF: bytes per channel in each planar block
    /// </summary>
    private int _block;

    /// <summary>
    /// DSF: the file stores the least significant bit first
    /// </summary>
    private bool _reverse;

    /// <summary>
    /// DSF: bits per channel still to read; otherwise payload bytes still to read. <see langword="null"/> when unknown, as
    /// in a file still being written.
    /// </summary>
    private ulong? _remaining;

    /// <summary>
    /// DSF: one planar block group as read
    /// </summary>
    private byte[]? _planar;

    /// <summary>
    /// DSF: interleaved bytes read but not yet returned, from <see cref="_cursor"/> to <see cref="_pendingEnd"/>
    /// </summary>
    private byte[]? _pending;

    /// <summary>
    /// Start of the pending bytes
    /// </summary>
    private int _cursor;

    /// <summary>
    /// End of the pending bytes
    /// </summary>
    private int _pendingEnd;

    #endregion

    #region Constructor

    /// <summary>
    /// A reader of the stream that comes from <paramref name="source"/> or, when it is <see langword="null"/>, from <paramref name="pipe"/>
    /// </summary>
    /// <param name="source">The source of the track, when the stream comes from the music server</param>
    /// <param name="pipe">The standard output of a SoX process, when the stream comes from one</param>
    /// <param name="cancel">Stops every read of the pipe</param>
    private DsdReader(TrackSource? source, Stream? pipe, CancellationToken cancel)
    {
        this._source = source;
        this._pipe = pipe;
        this._cancel = cancel;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Parses the header of the stream of a source and goes to <paramref name="start"/>. The reader owns the source.
    /// </summary>
    /// <param name="source">The source of the stream</param>
    /// <param name="start">Where the payload starts, rounded to the nearest channel frame</param>
    /// <returns>The reader and its format</returns>
    /// <exception cref="InvalidDataException">The container is not a supported DSF or DFF stream</exception>
    public static Task<OpenedDsd> OpenAsync(TrackSource source, TimeSpan start) =>
        new DsdReader(source, null, CancellationToken.None).OpenSourceAsync(start);

    /// <summary>
    /// Parses the header of a DSD stream a SoX process writes to <paramref name="stdout"/>; <paramref name="cancel"/>
    /// stops every read of the pipe. The reader owns the stream.
    /// </summary>
    /// <param name="stdout">The standard output of the SoX process</param>
    /// <param name="cancel">Stops every read of the pipe</param>
    /// <returns>The reader and its format</returns>
    /// <exception cref="InvalidDataException">The container is not a supported DSF or DFF stream</exception>
    public static Task<OpenedDsd> OpenPipeAsync(Stream stdout, CancellationToken cancel) =>
        new DsdReader(null, stdout, cancel).OpenSourceAsync(TimeSpan.Zero);

    /// <summary>
    /// The reader of a source without a container, whose bytes are already those the reader yields. The reader owns the
    /// source.
    /// </summary>
    /// <param name="source">The source of the stream</param>
    /// <returns>The reader</returns>
    public static DsdReader OfRaw(TrackSource source) => new DsdReader(source, null, CancellationToken.None) { _channels = 2 };

    /// <summary>
    /// Reads whole channel frames into <paramref name="destination"/>, at most its length
    /// </summary>
    /// <param name="destination">Where the frames go</param>
    /// <returns>The bytes written and the bits per channel they hold; 0 bytes at the end of the payload</returns>
    /// <exception cref="InvalidDataException">
    /// The payload is truncated, or <paramref name="destination"/> cannot hold one channel frame
    /// </exception>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<DsdRead> ReadAsync(Memory<byte> destination)
    {
        if (this._cursor < this._pendingEnd)
            return this.Take(destination.Span);
        if (this._remaining == 0)
            return new DsdRead(0, 0);
        if (!this._dsf)
            return await this.ReadInterleavedAsync(destination);
        return await this.ReadGroupAsync() ? this.Take(destination.Span) : new DsdRead(0, 0);
    }

    /// <summary>
    /// Ends the read of a source in progress and every later one; see <see cref="TrackSource.Abort"/>
    /// </summary>
    public void Abort() => this._source?.Abort();

    /// <inheritdoc/>
    public void Dispose()
    {
        this._source?.Dispose();
        this._pipe?.Dispose();
        foreach (byte[]? buffer in new byte[]?[] { this._scratch, this._planar, this._pending })
        {
            if (buffer is not null)
                ArrayPool<byte>.Shared.Return(buffer);
        }
        this._scratch = null;
        this._planar = null;
        this._pending = null;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Parses the container header and goes to <paramref name="start"/> in the payload; on failure the reader and its
    /// source are disposed
    /// </summary>
    /// <param name="start">Where the payload starts</param>
    /// <returns>The reader and its format</returns>
    private async Task<OpenedDsd> OpenSourceAsync(TimeSpan start)
    {
        try
        {
            await this.ExactAsync(this._scratch.AsMemory(0, 4));
            uint rate;
            if (this._scratch.AsSpan(0, 4).SequenceEqual("DSD "u8))
            {
                rate = await this.DsfAsync();
            }
            else if (this._scratch.AsSpan(0, 4).SequenceEqual("FRM8"u8))
            {
                rate = await this.DffAsync();
            }
            else
            {
                throw new InvalidDataException("DSD source is neither DSF nor DFF");
            }
            // The header is parsed: the scratch buffer is not needed while the payload is read
            ArrayPool<byte>.Shared.Return(this._scratch!);
            this._scratch = null;
            if (start > TimeSpan.Zero)
                await this.PassAsync(TrackStart.SampleAt(start, rate / 8));
            return new OpenedDsd(this, new AudioFormat.Dsd
            {
                Packing = DsdPacking.Raw,
                Layout = DsdLayout.Interleaved,
                BitRateHz = rate,
                Channels = 2,
                BitOrder = DsdBitOrder.MsbFirst,
            });
        }
        catch
        {
            this.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Parses the DSF chunks after the identifier, up to the data chunk
    /// </summary>
    /// <returns>The bit rate</returns>
    private async Task<uint> DsfAsync()
    {
        byte[] scratch = this._scratch!;
        await this.ExactAsync(scratch.AsMemory(0, 24));
        bool provisional = BinaryPrimitives.ReadUInt64LittleEndian(scratch.AsSpan(8)) == 0;
        if (BinaryPrimitives.ReadUInt64LittleEndian(scratch) != 28)
            throw new InvalidDataException("invalid DSF root");
        DsfFormat? format = null;
        while (true)
        {
            await this.ExactAsync(scratch.AsMemory(0, 12));
            ulong size = BinaryPrimitives.ReadUInt64LittleEndian(scratch.AsSpan(4));
            if (size < 12)
                throw new InvalidDataException("invalid DSF chunk");
            if (scratch.AsSpan(0, 4).SequenceEqual("fmt "u8))
            {
                if (size != 52 || format is not null)
                    throw new InvalidDataException("invalid DSF fmt");
                format = await this.DsfFormatAsync();
            }
            else if (scratch.AsSpan(0, 4).SequenceEqual("data"u8))
            {
                if (format is null)
                    throw new InvalidDataException("DSF data before fmt");
                if (!provisional && format.Samples != Unknown)
                {
                    if (format.Samples % 8 != 0)
                        throw new InvalidDataException("DSF samples not byte aligned");
                    this._remaining = format.Samples;
                }
                this._dsf = true;
                return format.Rate;
            }
            else
            {
                await this.SkipAsync(size - 12);
            }
        }
    }

    /// <summary>
    /// Parses the body of the DSF fmt chunk and takes the layout of the payload from it
    /// </summary>
    /// <returns>The bit rate and the sample count per channel</returns>
    private async Task<DsfFormat> DsfFormatAsync()
    {
        byte[] scratch = this._scratch!;
        await this.ExactAsync(scratch.AsMemory(0, 40));
        Span<byte> body = scratch.AsSpan(0, 40);
        uint channels = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(12));
        uint rate = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(16));
        uint order = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(20));
        ulong samples = BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(24));
        uint block = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(32));
        if (BinaryPrimitives.ReadUInt32LittleEndian(body) != 1
            || BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)) != 0
            || channels != 2
            || (order != 1 && order != 8)
            || rate == 0
            || block == 0
            || block > MaxDsfBlock)
        {
            throw new InvalidDataException("unsupported DSF tuple");
        }
        this._channels = (int)channels;
        this._reverse = order == 1;
        this._block = (int)block;
        return new DsfFormat(rate, samples);
    }

    /// <summary>
    /// Parses the DFF chunks after the identifier, up to the sound data chunk
    /// </summary>
    /// <returns>The bit rate</returns>
    private async Task<uint> DffAsync()
    {
        byte[] scratch = this._scratch!;
        await this.ExactAsync(scratch.AsMemory(0, 12));
        if (!scratch.AsSpan(8, 4).SequenceEqual("DSD "u8))
            throw new InvalidDataException("invalid DFF root");
        DffSound sound = new DffSound(null, null);
        while (true)
        {
            await this.ExactAsync(scratch.AsMemory(0, 12));
            ulong size = BinaryPrimitives.ReadUInt64BigEndian(scratch.AsSpan(4));
            if (scratch.AsSpan(0, 4).SequenceEqual("PROP"u8))
            {
                sound = await this.DffPropertiesAsync(size, sound);
            }
            else if (scratch.AsSpan(0, 4).SequenceEqual("DSD "u8))
            {
                if (sound.Channels is not int count)
                    throw new InvalidDataException("DFF channels missing");
                if (sound.Rate is not uint bitRate)
                    throw new InvalidDataException("DFF rate missing");
                if (count != 2 || bitRate == 0 || (size != Unknown && size % (ulong)count != 0))
                    throw new InvalidDataException("unsupported DFF tuple");
                this._channels = count;
                this._remaining = size == Unknown ? null : size;
                return bitRate;
            }
            else if (scratch.AsSpan(0, 4).SequenceEqual("DST "u8))
            {
                throw new InvalidDataException("DST unsupported");
            }
            else
            {
                await this.SkipAsync(size);
                if ((size & 1) != 0)
                    await this.SkipAsync(1);
            }
        }
    }

    /// <summary>
    /// Parses the body of a DFF PROP chunk of <paramref name="size"/> bytes: the sound properties update
    /// <paramref name="found"/>, other properties are skipped
    /// </summary>
    /// <param name="size">The bytes of the chunk body</param>
    /// <param name="found">The sound properties found in earlier chunks</param>
    /// <returns>The sound properties found so far</returns>
    private async Task<DffSound> DffPropertiesAsync(ulong size, DffSound found)
    {
        byte[] scratch = this._scratch!;
        if (size < 4)
            throw new InvalidDataException("invalid DFF PROP");
        await this.ExactAsync(scratch.AsMemory(0, 4));
        ulong left = size - 4;
        if (!scratch.AsSpan(0, 4).SequenceEqual("SND "u8))
        {
            await this.SkipAsync(left);
            return found;
        }
        uint? rate = found.Rate;
        int? channels = found.Channels;
        while (left >= 12)
        {
            await this.ExactAsync(scratch.AsMemory(0, 12));
            ulong length = BinaryPrimitives.ReadUInt64BigEndian(scratch.AsSpan(4));
            left -= 12;
            if (length > left)
                throw new InvalidDataException("DFF nested chunk overflow");
            Span<byte> id = scratch.AsSpan(0, 4);
            if (id.SequenceEqual("FS  "u8) && length >= 4)
            {
                await this.ExactAsync(scratch.AsMemory(0, 4));
                rate = BinaryPrimitives.ReadUInt32BigEndian(scratch);
                await this.SkipAsync(length - 4);
            }
            else if (id.SequenceEqual("CHNL"u8) && length >= 2)
            {
                await this.ExactAsync(scratch.AsMemory(0, 2));
                channels = BinaryPrimitives.ReadUInt16BigEndian(scratch);
                await this.SkipAsync(length - 2);
            }
            else if (id.SequenceEqual("CMPR"u8) && length >= 4)
            {
                await this.ExactAsync(scratch.AsMemory(0, 4));
                if (!scratch.AsSpan(0, 4).SequenceEqual("DSD "u8))
                    throw new InvalidDataException("DST unsupported");
                await this.SkipAsync(length - 4);
            }
            else if (id.SequenceEqual("DST "u8))
            {
                throw new InvalidDataException("DST unsupported");
            }
            else
            {
                await this.SkipAsync(length);
            }
            // Chunks are padded to an even length
            ulong physical = length + (length & 1);
            if ((length & 1) != 0)
                await this.SkipAsync(1);
            if (physical > left)
                throw new InvalidDataException("DFF PROP underflow");
            left -= physical;
        }
        if (left != 0)
            await this.SkipAsync(left);
        return new DffSound(rate, channels);
    }

    /// <summary>
    /// Goes past the first <paramref name="frames"/> channel frames of the payload: a DSF source at the block group
    /// that holds the next one, a DFF source by reading them
    /// </summary>
    /// <param name="frames">The channel frames, of one byte per channel</param>
    private async Task PassAsync(ulong frames)
    {
        if (!this._dsf)
        {
            ulong bytes = Math.Min(frames * (ulong)this._channels, this._remaining ?? ulong.MaxValue);
            await this._source!.DropAsync(bytes);
            this._remaining -= bytes;
            return;
        }
        frames = Math.Min(frames, this._remaining / 8 ?? ulong.MaxValue);
        ulong groups = frames / (ulong)this._block;
        await this._source!.SkipAsync(groups * (ulong)(this._block * this._channels));
        this._remaining -= groups * (ulong)this._block * 8;
        int rest = (int)(frames % (ulong)this._block) * this._channels;
        if (rest > 0 && await this.ReadGroupAsync())
            this._cursor = Math.Min(rest, this._pendingEnd);
    }

    /// <summary>
    /// Reads payload already interleaved straight into <paramref name="destination"/>
    /// </summary>
    /// <param name="destination">Where the frames go</param>
    /// <returns>The bytes written and the bits per channel they hold</returns>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<DsdRead> ReadInterleavedAsync(Memory<byte> destination)
    {
        int limit = destination.Length / this._channels * this._channels;
        if (limit == 0)
            throw new InvalidDataException("DSD payload limit below channel frame");
        if (this._remaining is ulong left)
            limit = (int)Math.Min(left, (ulong)limit);
        int count = await this.ReadSourceAsync(destination.Slice(0, limit));
        // A seek resends the header of the whole file, so the stream may end before the data length it declares
        if (count == 0)
            return new DsdRead(0, 0);
        // A read may end inside a channel frame; the rest of the frame must follow
        int partial = count % this._channels;
        if (partial != 0)
        {
            int end = count + this._channels - partial;
            try
            {
                await this.ExactAsync(destination.Slice(count, end - count));
            }
            catch (InvalidDataException)
            {
                throw new InvalidDataException("DSD channel truncation");
            }
            count = end;
        }
        if (this._remaining is ulong rest)
            this._remaining = rest - Math.Min(rest, (ulong)count);
        return new DsdRead(count, (uint)(count / this._channels * 8));
    }

    /// <summary>
    /// Copies whole channel frames of the pending bytes into <paramref name="destination"/>
    /// </summary>
    /// <param name="destination">Where the frames go</param>
    /// <returns>The bytes written and the bits per channel they hold</returns>
    private DsdRead Take(Span<byte> destination)
    {
        int count = Math.Min(this._pendingEnd - this._cursor, destination.Length) / this._channels * this._channels;
        if (count == 0)
            throw new InvalidDataException("DSD payload limit below channel frame");
        this._pending.AsSpan(this._cursor, count).CopyTo(destination);
        this._cursor += count;
        if (this._cursor == this._pendingEnd)
        {
            this._cursor = 0;
            this._pendingEnd = 0;
        }
        return new DsdRead(count, (uint)(count / this._channels * 8));
    }

    /// <summary>
    /// Reads from the source or from the pipe
    /// </summary>
    /// <param name="destination">Where the bytes go</param>
    /// <returns>The bytes read; 0 at the end of the stream</returns>
    private ValueTask<int> ReadSourceAsync(Memory<byte> destination) =>
        this._source is not null ? this._source.ReadAsync(destination) : this._pipe!.ReadAsync(destination, this._cancel);

    /// <summary>
    /// Fills <paramref name="target"/>, or as much of it as the stream has left
    /// </summary>
    /// <param name="target">Where the bytes go</param>
    /// <returns>The bytes read, fewer than asked for at the end of the stream</returns>
    private ValueTask<int> FillAsync(Memory<byte> target) =>
        this._source is not null
            ? this._source.FillAsync(target)
            : this._pipe!.ReadAtLeastAsync(target, target.Length, throwOnEndOfStream: false, this._cancel);

    /// <summary>
    /// Fills <paramref name="target"/> completely, failing at the end of the stream
    /// </summary>
    /// <param name="target">Where the bytes go</param>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
    private async ValueTask ExactAsync(Memory<byte> target)
    {
        if (await this.FillAsync(target) < target.Length)
            throw new InvalidDataException("container truncated");
    }

    /// <summary>
    /// Reads and drops <paramref name="remaining"/> bytes
    /// </summary>
    /// <param name="remaining">The bytes to drop</param>
    private async ValueTask SkipAsync(ulong remaining)
    {
        if (this._source is not null)
        {
            await this._source.SkipAsync(remaining);
            return;
        }
        while (remaining > 0)
        {
            int count = (int)Math.Min(remaining, ScratchBytes);
            await this.ExactAsync(this._scratch.AsMemory(0, count));
            remaining -= (ulong)count;
        }
    }

    /// <summary>
    /// Reads the next planar block group of a DSF payload and leaves it interleaved in the pending bytes
    /// </summary>
    /// <returns>Whether there was one before the end of the stream</returns>
    /// <exception cref="InvalidDataException">The group is truncated</exception>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<bool> ReadGroupAsync()
    {
        int physical = this._block * this._channels;
        this._planar ??= ArrayPool<byte>.Shared.Rent(physical);
        this._pending ??= ArrayPool<byte>.Shared.Rent(physical);
        int count = await this.FillAsync(this._planar.AsMemory(0, physical));
        // A seek resends the header of the whole file, so the stream may end before the sample count it declares
        if (count == 0)
            return false;
        if (count != physical)
            throw new InvalidDataException("DSF truncated group");
        int valid = this._remaining is ulong bits ? (int)Math.Min(bits / 8, (ulong)this._block) : this._block;
        // The planar block group becomes interleaved channel frames
        Span<byte> planar = this._planar.AsSpan(0, physical);
        Span<byte> pending = this._pending.AsSpan(0, valid * this._channels);
        for (int index = 0; index < valid; index++)
        {
            for (int channel = 0; channel < this._channels; channel++)
            {
                byte value = planar[channel * this._block + index];
                pending[index * this._channels + channel] = this._reverse ? Reversed[value] : value;
            }
        }
        if (this._remaining is ulong left)
            this._remaining = left - Math.Min(left, (ulong)valid * 8);
        this._cursor = 0;
        this._pendingEnd = valid * this._channels;
        return true;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Body bytes received by a source, ICY metadata included; 0 for a pipe
    /// </summary>
    public ulong TransportBytes => this._source?.TransportBytes ?? 0;

    #endregion

    #region Nested classes

    /// <summary>
    /// What the DSF fmt chunk declares beyond the layout of the payload
    /// </summary>
    /// <param name="Rate">The bit rate</param>
    /// <param name="Samples">The sample count per channel, <see cref="Unknown"/> when not known</param>
    private sealed record DsfFormat(uint Rate, ulong Samples);

    /// <summary>
    /// The DFF sound properties found so far
    /// </summary>
    /// <param name="Rate">The bit rate</param>
    /// <param name="Channels">The channel count</param>
    private sealed record DffSound(uint? Rate, int? Channels);

    #endregion
}
