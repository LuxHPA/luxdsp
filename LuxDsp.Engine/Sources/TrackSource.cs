// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Pipeline;
using System.Buffers;
using System.Runtime.CompilerServices;

namespace LuxDsp.Engine.Sources;

/// <summary>
/// The opened source of a track
/// </summary>
/// <param name="Source">The source, positioned at the audio</param>
/// <param name="Head">The response head of an HTTP source; <see langword="null"/> for a pushed one</param>
internal sealed record OpenedTrackSource(TrackSource Source, ResponseHead? Head);

/// <summary>
/// Body bytes received by a source, ICY metadata included, readable from any thread
/// </summary>
internal sealed class TransportCounter
{
    #region Fields

    /// <summary>
    /// The bytes received so far
    /// </summary>
    private ulong _bytes;

    #endregion

    #region Public methods

    /// <summary>
    /// Counts <paramref name="count"/> more bytes
    /// </summary>
    /// <param name="count">The bytes received</param>
    public void Add(int count) => Interlocked.Add(ref this._bytes, (ulong)count);

    #endregion

    #region Properties

    /// <summary>
    /// The bytes received so far
    /// </summary>
    public ulong Bytes => Volatile.Read(ref this._bytes);

    #endregion
}

/// <summary>
/// The bytes of a track, whichever way they arrive
/// </summary>
internal abstract class TrackSource : IDisposable
{
    #region Fields

    /// <summary>
    /// Audio bytes put back by <see cref="Unread"/>, from <see cref="_returnedStart"/> to <see cref="_returnedEnd"/>
    /// </summary>
    private byte[]? _returned;

    /// <summary>
    /// Start of the bytes put back
    /// </summary>
    private int _returnedStart;

    /// <summary>
    /// End of the bytes put back
    /// </summary>
    private int _returnedEnd;

    #endregion

    #region Constructor

    /// <summary>
    /// A source whose reads <paramref name="interruption"/> ends
    /// </summary>
    /// <param name="interruption">Ends the reads; the source owns it</param>
    protected TrackSource(CancellationTokenSource interruption)
    {
        this.Interruption = interruption;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Reads audio bytes into <paramref name="destination"/>
    /// </summary>
    /// <param name="destination">Where the bytes go</param>
    /// <returns>The bytes read; 0 at the end of the audio</returns>
    public ValueTask<int> ReadAsync(Memory<byte> destination)
    {
        if (this._returned is null)
            return this.ReadNextAsync(destination);

        int returned = Math.Min(destination.Length, this._returnedEnd - this._returnedStart);
        this._returned.AsSpan(this._returnedStart, returned).CopyTo(destination.Span);
        this._returnedStart += returned;
        if (this._returnedStart == this._returnedEnd)
            this.DropReturned();

        return ValueTask.FromResult(returned);
    }

    /// <summary>
    /// Puts audio bytes back in front of the body; the next reads return them first
    /// </summary>
    /// <param name="bytes">The bytes to put back</param>
    public void Unread(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return;

        if (this._returned is not null && bytes.Length <= this._returnedStart)
        {
            this._returnedStart -= bytes.Length;
            bytes.CopyTo(this._returned.AsSpan(this._returnedStart));
            return;
        }

        int held = this.Returned;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bytes.Length + held);
        bytes.CopyTo(buffer);
        if (this._returned is not null)
        {
            this._returned.AsSpan(this._returnedStart, held).CopyTo(buffer.AsSpan(bytes.Length));
            ArrayPool<byte>.Shared.Return(this._returned);
        }

        this._returned = buffer;
        this._returnedStart = 0;
        this._returnedEnd = bytes.Length + held;
    }

    /// <summary>
    /// Fills <paramref name="destination"/>, or as much of it as the audio has left
    /// </summary>
    /// <param name="destination">Where the bytes go</param>
    /// <returns>The bytes read, fewer than asked for at the end of the audio</returns>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> FillAsync(Memory<byte> destination)
    {
        int filled = 0;
        while (filled < destination.Length)
        {
            int count = await this.ReadAsync(destination.Slice(filled));
            if (count == 0)
                break;

            filled += count;
        }

        return filled;
    }

    /// <summary>
    /// Reads and drops <paramref name="count"/> bytes, or what is left before the end of the audio
    /// </summary>
    /// <param name="count">The bytes to drop</param>
    public async ValueTask DropAsync(ulong count)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(PipelineFormat.SourceReadBytes);
        try
        {
            while (count > 0)
            {
                int wanted = (int)Math.Min(count, PipelineFormat.SourceReadBytes);
                int dropped = await this.ReadAsync(buffer.AsMemory(0, wanted));
                if (dropped == 0)
                    return;

                count -= (ulong)dropped;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Goes past the next <paramref name="count"/> bytes, or to the end of the audio
    /// </summary>
    /// <param name="count">The bytes to pass</param>
    /// <returns>A task that completes once the next read returns what follows them</returns>
    public virtual ValueTask SkipAsync(ulong count) => this.DropAsync(count);

    /// <summary>
    /// Ends the read in progress and every later one: a reader that stops the source from another task does not wait
    /// for the next bytes
    /// </summary>
    public void Abort() => this.Interruption.Cancel();

    /// <inheritdoc/>
    public virtual void Dispose()
    {
        this.Interruption.Dispose();
        this.DropReturned();
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// Reads the next audio bytes of the track into <paramref name="destination"/>
    /// </summary>
    /// <param name="destination">Where the bytes go</param>
    /// <returns>The bytes read; 0 at the end of the audio</returns>
    protected abstract ValueTask<int> ReadNextAsync(Memory<byte> destination);

    /// <summary>
    /// Forgets the bytes put back by <see cref="Unread"/>
    /// </summary>
    protected void DropReturned()
    {
        if (this._returned is null)
            return;

        ArrayPool<byte>.Shared.Return(this._returned);
        this._returned = null;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Body bytes received, ICY metadata included, shared with whoever reports the transfer
    /// </summary>
    public TransportCounter Transport { get; } = new TransportCounter();

    /// <summary>
    /// Body bytes received so far, ICY metadata included
    /// </summary>
    public ulong TransportBytes => this.Transport.Bytes;

    /// <summary>
    /// Bytes put back by <see cref="Unread"/> and not read again yet
    /// </summary>
    protected int Returned => this._returned is null ? 0 : this._returnedEnd - this._returnedStart;

    /// <summary>
    /// Ends the reads when cancelled
    /// </summary>
    protected CancellationTokenSource Interruption { get; }

    #endregion
}
