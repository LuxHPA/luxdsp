// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using System.Threading.Channels;

namespace LuxDsp.Engine.Sources;

/// <summary>
/// The parsed response status and headers
/// </summary>
/// <param name="Raw">The header block as received, through the blank line</param>
/// <param name="Status">The status code; 200 for <c>ICY 200 OK</c></param>
/// <param name="ContentType">The <c>Content-Type</c>, read as Latin-1</param>
/// <param name="ContentLength">The <c>Content-Length</c></param>
/// <param name="Chunked">The body uses the chunked transfer coding</param>
/// <param name="IcyMetaint">The audio bytes between two ICY metadata blocks</param>
internal sealed record ResponseHead(
    byte[] Raw,
    ushort Status,
    string? ContentType,
    ulong? ContentLength,
    bool Chunked,
    uint? IcyMetaint);

/// <summary>
/// An opened HTTP source with the head of its response
/// </summary>
/// <param name="Source">The source, positioned at the body</param>
/// <param name="Head">The response head</param>
internal sealed record OpenedHttpSource(HttpSource Source, ResponseHead Head);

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
/// Minimal HTTP/1.1 and ICY client for the stream the music server serves: it sends the request the music server
/// supplied unchanged, then reads an identity or chunked body and strips ICY metadata. Reads return the audio body.
/// </summary>
/// <remarks>
/// The bytes arrive through a pipe that holds what the socket delivered; the reads copy out of it and their state
/// machines come from a pool, so reading the body does not allocate.
/// </remarks>
internal sealed class HttpSource : IDisposable
{
    #region Constants

    /// <summary>
    /// Longest request, response header block or trailer block, in bytes
    /// </summary>
    private const int HeaderLimit = 4095;

    /// <summary>
    /// Longest chunk-size or trailer line, its CRLF included
    /// </summary>
    private const int LineLimit = 256;

    /// <summary>
    /// Longest ICY metadata block: its length byte counts blocks of 16 bytes
    /// </summary>
    private const int IcyMetadataLimit = 255 * 16;

    /// <summary>
    /// Bytes the receive pipe asks the socket for at once
    /// </summary>
    private const int ReceiveBytes = 32 * 1024;

    #endregion

    #region Static fields

    /// <summary>
    /// Time allowed for each connect, write and read
    /// </summary>
    private static readonly TimeSpan s_ioTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Characters of an HTTP header name
    /// </summary>
    private static readonly SearchValues<byte> s_tokenCharacters =
        SearchValues.Create("!#$%&'*+-.^_`|~0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz"u8);

    #endregion

    #region Fields

    /// <summary>
    /// The connection to the music server
    /// </summary>
    private readonly Socket _socket;

    /// <summary>
    /// The connection as a stream, which the request is written to
    /// </summary>
    private readonly NetworkStream _stream;

    /// <summary>
    /// The bytes received and not yet consumed
    /// </summary>
    private readonly PipeReader _reader;

    /// <summary>
    /// Stops every wait of the source
    /// </summary>
    private readonly CancellationToken _cancel;

    /// <summary>
    /// Cancelled by <see cref="_cancel"/> or by the timer armed around each wait on the network
    /// </summary>
    private readonly CancellationTokenSource _timeout;

    /// <summary>
    /// One byte read on its own: an ICY length byte or a character of a chunk line
    /// </summary>
    private readonly byte[] _single = new byte[1];

    /// <summary>
    /// The chunk line being read
    /// </summary>
    private readonly byte[] _line = new byte[LineLimit];

    /// <summary>
    /// The body uses the chunked transfer coding
    /// </summary>
    private bool _chunked;

    /// <summary>
    /// Identity body bytes still to read; <see langword="null"/> without a <c>Content-Length</c>
    /// </summary>
    private ulong? _identityRemaining;

    /// <summary>
    /// Data bytes of the current chunk still to read
    /// </summary>
    private ulong _chunkRemaining;

    /// <summary>
    /// The last chunk and its trailers have been read
    /// </summary>
    private bool _chunkDone;

    /// <summary>
    /// Audio bytes between two ICY metadata blocks; <see langword="null"/> without ICY metadata
    /// </summary>
    private int? _icyInterval;

    /// <summary>
    /// Audio bytes before the next ICY length byte
    /// </summary>
    private int _icyAudioRemaining;

    /// <summary>
    /// Bytes of the current ICY metadata block still to read
    /// </summary>
    private int _icyMetadataRemaining;

    /// <summary>
    /// The ICY metadata block being read, allocated with the first one
    /// </summary>
    private byte[]? _icyMetadata;

    /// <summary>
    /// Bytes of the current ICY metadata block read so far
    /// </summary>
    private int _icyMetadataLength;

    /// <summary>
    /// Where the ICY metadata blocks go, when someone listens
    /// </summary>
    private ChannelWriter<byte[]>? _metadata;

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
    /// A source on the connected <paramref name="socket"/>
    /// </summary>
    /// <param name="socket">The connection to the music server</param>
    /// <param name="cancel">Stops every wait of the source</param>
    /// <param name="timeout">Cancelled by <paramref name="cancel"/> or by the timer armed around each wait</param>
    private HttpSource(Socket socket, CancellationToken cancel, CancellationTokenSource timeout)
    {
        this._socket = socket;
        this._stream = new NetworkStream(socket, ownsSocket: false);
        this._reader = PipeReader.Create(this._stream, new StreamPipeReaderOptions(bufferSize: ReceiveBytes, leaveOpen: true));
        this._cancel = cancel;
        this._timeout = timeout;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Connects to <paramref name="endpoint"/>, sends <paramref name="request"/> and reads the response headers.
    /// <paramref name="cancel"/> stops every later read as well.
    /// </summary>
    /// <param name="endpoint">The music server</param>
    /// <param name="request">The request the music server supplied</param>
    /// <param name="cancel">Stops the open and every later read</param>
    /// <returns>The source and the response head</returns>
    /// <exception cref="ArgumentException">The request is empty or longer than the header limit</exception>
    /// <exception cref="InvalidDataException">The response headers are malformed</exception>
    /// <exception cref="TimeoutException">The connect, the write or a read took too long</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancel"/> was cancelled</exception>
    /// <exception cref="SocketException">The connection failed</exception>
    public static async Task<OpenedHttpSource> OpenAsync(IPEndPoint endpoint, ReadOnlyMemory<byte> request, CancellationToken cancel)
    {
        if (request.IsEmpty || request.Length > HeaderLimit)
            throw new ArgumentException("HTTP source request is empty or exceeds the header limit", nameof(request));

        Socket socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        HttpSource? source = null;
        try
        {
            timeout.CancelAfter(s_ioTimeout);
            try
            {
                await socket.ConnectAsync(endpoint, timeout.Token);
                source = new HttpSource(socket, cancel, timeout);
                timeout.CancelAfter(s_ioTimeout);
                await source._stream.WriteAsync(request, timeout.Token);
            }
            catch (OperationCanceledException)
            {
                throw Interrupted(cancel, source is null ? "HTTP source connect timed out" : "HTTP source request write timed out");
            }

            timeout.CancelAfter(Timeout.Infinite);
            ResponseHead head = await source.ReadHeadAsync();
            source._chunked = head.Chunked;
            source._identityRemaining = head.ContentLength;
            if (head.IcyMetaint.HasValue && head.IcyMetaint.Value != 0)
            {
                source._icyInterval = (int)head.IcyMetaint.Value;
                source._icyAudioRemaining = (int)head.IcyMetaint.Value;
            }

            return new OpenedHttpSource(source, head);
        }
        catch
        {
            if (source is null)
            {
                socket.Dispose();
                timeout.Dispose();
            }
            else
            {
                source.Dispose();
            }

            throw;
        }
    }

    /// <summary>
    /// Reads audio bytes into <paramref name="destination"/>
    /// </summary>
    /// <param name="destination">Where the bytes go</param>
    /// <returns>The bytes read; 0 at the end of the body</returns>
    /// <exception cref="InvalidDataException">The body or its ICY metadata is malformed</exception>
    /// <exception cref="InvalidOperationException">The ICY metadata queue is full or closed</exception>
    /// <exception cref="TimeoutException">A read took too long</exception>
    /// <exception cref="OperationCanceledException">The source was cancelled</exception>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> ReadAsync(Memory<byte> destination)
    {
        if (this._returned is not null)
        {
            int returned = Math.Min(destination.Length, this._returnedEnd - this._returnedStart);
            this._returned.AsSpan(this._returnedStart, returned).CopyTo(destination.Span);
            this._returnedStart += returned;
            if (this._returnedStart == this._returnedEnd)
            {
                ArrayPool<byte>.Shared.Return(this._returned);
                this._returned = null;
            }

            return returned;
        }

        if (!this._icyInterval.HasValue)
            return await this.ReadBodyAsync(destination);

        int interval = this._icyInterval.Value;
        while (true)
        {
            while (this._icyMetadataRemaining != 0)
            {
                this._icyMetadata ??= new byte[IcyMetadataLimit];
                int count = await this.ReadBodyAsync(this._icyMetadata.AsMemory(this._icyMetadataLength, this._icyMetadataRemaining));
                if (count == 0)
                    throw new InvalidDataException("ICY metadata ended prematurely");

                this._icyMetadataLength += count;
                this._icyMetadataRemaining -= count;
                if (this._icyMetadataRemaining == 0 && this._icyMetadataLength > 0 && this._metadata is not null)
                {
                    // Each block that reaches the queue is its own copy: the queue owns it
                    if (!this._metadata.TryWrite(this._icyMetadata.AsSpan(0, this._icyMetadataLength).ToArray()))
                        throw new InvalidOperationException("bounded ICY metadata queue is unavailable");

                    this._icyMetadataLength = 0;
                }
            }

            if (this._icyAudioRemaining == 0)
            {
                if (await this.ReadBodyAsync(this._single) == 0)
                    return 0;

                this._icyMetadataRemaining = this._single[0] * 16;
                this._icyMetadataLength = 0;
                this._icyAudioRemaining = interval;
                continue;
            }

            int audio = await this.ReadBodyAsync(destination.Slice(0, Math.Min(destination.Length, this._icyAudioRemaining)));
            this._icyAudioRemaining -= audio;
            return audio;
        }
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

        int held = this._returned is null ? 0 : this._returnedEnd - this._returnedStart;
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
    /// Strips ICY metadata every <paramref name="interval"/> audio bytes, when the response did not announce it; 0
    /// does nothing
    /// </summary>
    /// <param name="interval">The audio bytes between two metadata blocks</param>
    /// <exception cref="InvalidDataException">The response announced another interval, or the interval does not fit an int</exception>
    public void ConfigureIcyMetadata(uint interval)
    {
        if (interval == 0)
            return;

        if (this._icyInterval.HasValue)
        {
            if (this._icyInterval.Value != interval)
                throw new InvalidDataException("ICY metadata interval conflicts with the HTTP response");

            return;
        }

        if (interval > int.MaxValue)
            throw new InvalidDataException("invalid icy-metaint");

        this._icyInterval = (int)interval;
        this._icyAudioRemaining = (int)interval;
    }

    /// <summary>
    /// Sends each non-empty ICY metadata block to <paramref name="metadata"/>, a bounded queue, which
    /// <see cref="Dispose"/> completes
    /// </summary>
    /// <param name="metadata">The bounded queue of the metadata blocks</param>
    public void SetMetadataSender(ChannelWriter<byte[]> metadata) => this._metadata = metadata;

    /// <summary>
    /// Ends the wait on the network in progress and every later one, as if they had timed out: a reader that stops
    /// the source from another task does not wait for the next bytes
    /// </summary>
    public void Abort() => this._timeout.Cancel();

    /// <inheritdoc/>
    public void Dispose()
    {
        this._metadata?.TryComplete();
        this._reader.Complete();
        this._stream.Dispose();
        this._socket.Dispose();
        this._timeout.Dispose();
        if (this._returned is not null)
        {
            ArrayPool<byte>.Shared.Return(this._returned);
            this._returned = null;
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The failure of a wait on the network that <see cref="_timeout"/> interrupted: the source was cancelled, or the
    /// wait took longer than <see cref="s_ioTimeout"/>
    /// </summary>
    /// <param name="cancel">Stops every wait of the source</param>
    /// <param name="timedOut">The message of a timeout</param>
    /// <returns>The exception to throw</returns>
    private static Exception Interrupted(CancellationToken cancel, string timedOut) =>
        cancel.IsCancellationRequested
            ? new OperationCanceledException("HTTP source cancelled", cancel)
            : new TimeoutException(timedOut);

    /// <summary>
    /// The bytes received and not yet consumed, at once when the pipe holds some, otherwise after a read from the
    /// network within <see cref="s_ioTimeout"/>
    /// </summary>
    /// <param name="timedOut">The message of a timeout</param>
    /// <returns>What the pipe holds</returns>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<ReadResult> ReceiveAsync(string timedOut)
    {
        if (this._reader.TryRead(out ReadResult buffered))
            return buffered;

        this._timeout.CancelAfter(s_ioTimeout);
        try
        {
            return await this._reader.ReadAsync(this._timeout.Token);
        }
        catch (OperationCanceledException)
        {
            throw Interrupted(this._cancel, timedOut);
        }
        finally
        {
            this._timeout.CancelAfter(Timeout.Infinite);
        }
    }

    /// <summary>
    /// Reads through the blank line that ends the headers, which must fit in <see cref="HeaderLimit"/> bytes
    /// </summary>
    /// <returns>The response status and headers</returns>
    private async ValueTask<ResponseHead> ReadHeadAsync()
    {
        while (true)
        {
            ReadResult result = await this.ReceiveAsync("HTTP response header timed out");
            ReadOnlySequence<byte> buffer = result.Buffer;
            ReadOnlySequence<byte> window = buffer.Length > HeaderLimit ? buffer.Slice(0, HeaderLimit) : buffer;
            SequenceReader<byte> reader = new SequenceReader<byte>(window);
            if (reader.TryReadTo(out ReadOnlySequence<byte> _, HeaderEnd, advancePastDelimiter: true))
            {
                byte[] raw = window.Slice(0, reader.Consumed).ToArray();
                this._reader.AdvanceTo(window.GetPosition(reader.Consumed));
                return ParseHead(raw);
            }

            if (window.Length == HeaderLimit)
                throw new InvalidDataException($"HTTP response headers exceed {HeaderLimit} bytes");

            if (result.IsCompleted)
                throw new InvalidDataException("HTTP source closed before response headers completed");

            this._reader.AdvanceTo(buffer.Start, buffer.End);
        }
    }

    /// <summary>
    /// Reads body bytes, stopping at the <c>Content-Length</c> or at the end of the chunks
    /// </summary>
    /// <param name="destination">Where the bytes go</param>
    /// <returns>The bytes read; 0 at the end of the body</returns>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> ReadBodyAsync(Memory<byte> destination)
    {
        if (destination.IsEmpty)
            return 0;

        if (this._chunked)
            return await this.ReadChunkedAsync(destination);

        if (!this._identityRemaining.HasValue)
            return await this.ReadRawAsync(destination);

        ulong remaining = this._identityRemaining.Value;
        if (remaining == 0)
            return 0;

        int count = await this.ReadRawAsync(destination.Slice(0, (int)Math.Min(remaining, (ulong)destination.Length)));
        if (count == 0)
            throw new InvalidDataException("HTTP source ended before Content-Length");

        this._identityRemaining = remaining - (ulong)count;
        return count;
    }

    /// <summary>
    /// Reads the data of the current chunk, opening the next one when it is used up
    /// </summary>
    /// <param name="destination">Where the bytes go</param>
    /// <returns>The bytes read; 0 after the last chunk and its trailers</returns>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> ReadChunkedAsync(Memory<byte> destination)
    {
        while (!this._chunkDone)
        {
            if (this._chunkRemaining == 0)
            {
                int length = await this.ReadLineAsync();

                // The size is hexadecimal, before any chunk extension
                ReadOnlySpan<byte> line = this._line.AsSpan(0, length);
                int extension = line.IndexOf((byte)';');
                ulong? size = ParseUnsigned(line.Slice(0, extension < 0 ? length : extension).Trim(AsciiWhitespace), NumberStyles.AllowHexSpecifier);
                if (!size.HasValue)
                    throw new InvalidDataException("invalid chunk size");

                if (size.Value == 0)
                {
                    await this.DropTrailersAsync();
                    this._chunkDone = true;
                    return 0;
                }

                this._chunkRemaining = size.Value;
                continue;
            }

            int count = await this.ReadRawAsync(destination.Slice(0, (int)Math.Min(this._chunkRemaining, (ulong)destination.Length)));
            if (count == 0)
                throw new InvalidDataException("HTTP chunk ended prematurely");

            this._chunkRemaining -= (ulong)count;
            if (this._chunkRemaining == 0 && await this.ReadLineAsync() != 0)
                throw new InvalidDataException("HTTP chunk lacks CRLF terminator");

            return count;
        }

        return 0;
    }

    /// <summary>
    /// Reads and drops the trailers after the last chunk, through the blank line, within the header limit
    /// </summary>
    /// <exception cref="InvalidDataException">The trailers exceed the header limit</exception>
    private async Task DropTrailersAsync()
    {
        int total = 0;
        int trailerLength;
        do
        {
            trailerLength = await this.ReadLineAsync();
            total += trailerLength + 2;
            if (total > HeaderLimit)
                throw new InvalidDataException("HTTP trailers exceed limit");
        }
        while (trailerLength != 0);
    }

    /// <summary>
    /// Reads a line into <see cref="_line"/>
    /// </summary>
    /// <returns>Its length without the CRLF</returns>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> ReadLineAsync()
    {
        int length = 0;
        while (true)
        {
            if (await this.ReadRawAsync(this._single) == 0)
                throw new InvalidDataException("HTTP chunk line ended prematurely");

            if (length == LineLimit)
                throw new InvalidDataException("HTTP chunk line exceeds limit");

            this._line[length++] = this._single[0];
            if (length >= 2 && this._line[length - 2] == '\r' && this._line[length - 1] == '\n')
                return length - 2;
        }
    }

    /// <summary>
    /// Reads body bytes as they arrive, counting them
    /// </summary>
    /// <param name="destination">Where the bytes go</param>
    /// <returns>The bytes read; 0 when the connection ends</returns>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> ReadRawAsync(Memory<byte> destination)
    {
        while (true)
        {
            ReadResult result = await this.ReceiveAsync("HTTP source read timed out");
            ReadOnlySequence<byte> buffer = result.Buffer;
            if (!buffer.IsEmpty)
            {
                int count = (int)Math.Min(destination.Length, buffer.Length);
                buffer.Slice(0, count).CopyTo(destination.Span);
                this._reader.AdvanceTo(buffer.GetPosition(count));
                this.Transport.Add(count);
                return count;
            }

            this._reader.AdvanceTo(buffer.End);
            if (result.IsCompleted)
                return 0;
        }
    }

    /// <summary>
    /// Parses the status line and the headers the source needs from <paramref name="raw"/>, which ends with the blank line
    /// </summary>
    /// <param name="raw">The header block as received</param>
    /// <returns>The response status and headers</returns>
    /// <exception cref="InvalidDataException">The header block is malformed or unsupported</exception>
    private static ResponseHead ParseHead(byte[] raw)
    {
        ReadOnlySpan<byte> block = raw.AsSpan(0, raw.Length - HeaderEnd.Length);
        for (int index = 0; index < block.Length; index++)
        {
            if ((block[index] == '\n' && (index == 0 || block[index - 1] != '\r'))
                || (block[index] == '\r' && (index + 1 == block.Length || block[index + 1] != '\n')))
            {
                throw new InvalidDataException("HTTP response uses a non-CRLF line ending");
            }
        }

        int end = block.IndexOf("\r\n"u8);
        ushort code = ParseStatus(end < 0 ? block : block.Slice(0, end));
        string? contentType = null;
        ulong? contentLength = null;
        bool chunked = false;
        bool transferEncodingSeen = false;
        uint? icyMetaint = null;
        ReadOnlySpan<byte> rest = end < 0 ? [] : block.Slice(end + 2);
        while (!rest.IsEmpty)
        {
            int next = rest.IndexOf("\r\n"u8);
            ReadOnlySpan<byte> line = next < 0 ? rest : rest.Slice(0, next);
            rest = next < 0 ? [] : rest.Slice(next + 2);
            if (line.IsEmpty)
                continue;

            int separator = line.IndexOf((byte)':');
            if (separator < 0)
                throw new InvalidDataException("malformed HTTP response header");

            ReadOnlySpan<byte> name = line.Slice(0, separator);
            if (name.IsEmpty || name.IndexOfAnyExcept(s_tokenCharacters) >= 0)
                throw new InvalidDataException("invalid HTTP header name");

            ReadOnlySpan<byte> value = line.Slice(separator + 1).Trim(AsciiWhitespace);
            if (Ascii.EqualsIgnoreCase(name, "content-type"u8))
            {
                contentType = Encoding.Latin1.GetString(value);
            }
            else if (Ascii.EqualsIgnoreCase(name, "content-length"u8))
            {
                if (contentLength is not null)
                    throw new InvalidDataException("duplicate Content-Length is unsupported");

                contentLength = ParseUnsigned(value, NumberStyles.None) ?? throw new InvalidDataException("invalid Content-Length");
            }
            else if (Ascii.EqualsIgnoreCase(name, "transfer-encoding"u8))
            {
                if (transferEncodingSeen)
                    throw new InvalidDataException("duplicate Transfer-Encoding is unsupported");

                transferEncodingSeen = true;

                // One coding only, and it must be chunked
                if (value.IndexOf((byte)',') >= 0 || !Ascii.EqualsIgnoreCase(value, "chunked"u8))
                    throw new InvalidDataException("unsupported Transfer-Encoding");

                chunked = true;
            }
            else if (Ascii.EqualsIgnoreCase(name, "icy-metaint"u8))
            {
                // The interval counts the bytes of one read buffer: it must fit an int
                ulong? interval = ParseUnsigned(value, NumberStyles.None);
                if (!interval.HasValue || interval.Value > int.MaxValue)
                    throw new InvalidDataException("invalid icy-metaint");

                icyMetaint = (uint)interval.Value;
            }
        }

        if (chunked && contentLength is not null)
            throw new InvalidDataException("Content-Length with chunked encoding is ambiguous");

        return new ResponseHead(raw, code, contentType, contentLength, chunked, icyMetaint);
    }

    /// <summary>
    /// The status code of <paramref name="statusLine"/>: its second word, or 200 for the <c>ICY 200 OK</c> a SHOUTcast
    /// server answers
    /// </summary>
    /// <param name="statusLine">The status line, without its CRLF</param>
    /// <returns>The status code</returns>
    /// <exception cref="InvalidDataException">The status line is not ASCII or has no valid code</exception>
    private static ushort ParseStatus(ReadOnlySpan<byte> statusLine)
    {
        if (!Utf8.IsValid(statusLine))
            throw new InvalidDataException("HTTP status line is not ASCII");

        string status = Encoding.UTF8.GetString(statusLine);
        string[] words = status.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
        ulong? parsedCode = words.Length > 1 ? ParseUnsigned(Encoding.UTF8.GetBytes(words[1]), NumberStyles.None) : null;
        if (parsedCode.HasValue && parsedCode.Value <= ushort.MaxValue)
            return (ushort)parsedCode.Value;

        if (status.Equals("ICY 200 OK", StringComparison.OrdinalIgnoreCase))
            return 200;

        throw new InvalidDataException("invalid HTTP/ICY status line");
    }

    /// <summary>
    /// An unsigned number in UTF-8 text, with an optional leading <c>+</c>; <see langword="null"/> when it is not one or
    /// does not fit 64 bits
    /// </summary>
    /// <param name="text">The text of the number</param>
    /// <param name="style">Decimal or hexadecimal</param>
    /// <returns>The number, if it is one</returns>
    private static ulong? ParseUnsigned(ReadOnlySpan<byte> text, NumberStyles style) =>
        ulong.TryParse(text.StartsWith("+"u8) ? text.Slice(1) : text, style, CultureInfo.InvariantCulture, out ulong number)
            ? number
            : null;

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
    /// The blank line that ends the headers
    /// </summary>
    private static ReadOnlySpan<byte> HeaderEnd => "\r\n\r\n"u8;

    /// <summary>
    /// Space, tab, line feed, form feed and carriage return
    /// </summary>
    private static ReadOnlySpan<byte> AsciiWhitespace => " \t\n\f\r"u8;

    #endregion
}
