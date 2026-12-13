using LuxDsp.Engine.Sources;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace LuxDsp.Tests;

/// <summary>
/// The HTTP and ICY client of the sources, against a loopback server that answers with fixed bytes
/// </summary>
public sealed class HttpSourceTests
{
    #region Public methods

    /// <summary>
    /// An identity body stops at its <c>Content-Length</c>, and the head carries the headers the source needs
    /// </summary>
    [Fact]
    public async Task IdentityBodyStopsAtContentLength()
    {
        using LoopbackSource loopback = await LoopbackSource.OpenAsync("HTTP/1.1 200 OK\r\nContent-Type: audio/flac\r\nContent-Length: 5\r\n\r\nHelloEXTRA");
        Assert.Equal(200, loopback.Head.Status);
        Assert.Equal("audio/flac", loopback.Head.ContentType);
        Assert.Equal(5UL, loopback.Head.ContentLength);
        Assert.False(loopback.Head.Chunked);
        Assert.Null(loopback.Head.IcyMetaint);
        Assert.Equal("Hello", Encoding.ASCII.GetString(await loopback.ReadAllAsync(3)));
    }

    /// <summary>
    /// A chunked body joins its chunks, ignoring chunk extensions and dropping the trailers
    /// </summary>
    [Fact]
    public async Task ChunkedBodyJoinsTheChunks()
    {
        using LoopbackSource loopback = await LoopbackSource.OpenAsync(
            "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n5;name=value\r\nHello\r\n7\r\n, world\r\n0\r\nX-Trailer: y\r\n\r\n");
        Assert.True(loopback.Head.Chunked);
        Assert.Equal("Hello, world", Encoding.ASCII.GetString(await loopback.ReadAllAsync(4)));
        Assert.Equal(0, await loopback.Source.ReadAsync(new byte[8]));
    }

    /// <summary>
    /// The ICY metadata blocks are stripped from the audio and sent, non-empty ones only, to the metadata queue
    /// </summary>
    [Fact]
    public async Task IcyMetadataIsStrippedAndSent()
    {
        byte[] body = [.. "ABCD"u8, 1, .. "StreamTitle='x';"u8, .. "EFGH"u8, 0, .. "IJ"u8];
        using LoopbackSource loopback = await LoopbackSource.OpenAsync([.. "ICY 200 OK\r\nicy-metaint: 4\r\n\r\n"u8, .. body]);
        Channel<byte[]> metadata = Channel.CreateBounded<byte[]>(4);
        loopback.Source.SetMetadataSender(metadata.Writer);
        Assert.Equal(200, loopback.Head.Status);
        Assert.Equal(4U, loopback.Head.IcyMetaint);
        Assert.Equal("ABCDEFGHIJ", Encoding.ASCII.GetString(await loopback.ReadAllAsync(16)));
        Assert.True(metadata.Reader.TryRead(out byte[]? block));
        Assert.Equal("StreamTitle='x';", Encoding.ASCII.GetString(block));
        Assert.False(metadata.Reader.TryRead(out _));
        Assert.Equal((ulong)body.Length, loopback.Source.TransportBytes);
    }

    /// <summary>
    /// Bytes put back come out first, then the rest of the body
    /// </summary>
    [Fact]
    public async Task UnreadBytesComeOutFirst()
    {
        using LoopbackSource loopback = await LoopbackSource.OpenAsync("HTTP/1.1 200 OK\r\n\r\nabcdef");
        byte[] first = new byte[3];
        Assert.Equal(3, await loopback.Source.ReadAsync(first));
        loopback.Source.Unread(first.AsSpan(1));
        loopback.Source.Unread(first.AsSpan(0, 1));
        Assert.Equal("abcdef", Encoding.ASCII.GetString(await loopback.ReadAllAsync(2)));
    }

    /// <summary>
    /// A malformed or unsupported response head is refused
    /// </summary>
    /// <param name="response">The response the server sends</param>
    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\nX-Header: a\nb\r\n\r\n")]
    [InlineData("HTTP/1.1 OK\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nBad Name: x\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nNo-Separator\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 1\r\nContent-Length: 1\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: x\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: gzip, chunked\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nTransfer-Encoding: chunked\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nContent-Length: 1\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nicy-metaint: 4294967296\r\n\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 1\r\n")]
    public async Task MalformedHeadIsRefused(string response)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => LoopbackSource.OpenAsync(response));
    }

    /// <summary>
    /// A chunk without its CRLF terminator is refused
    /// </summary>
    [Fact]
    public async Task ChunkWithoutTerminatorIsRefused()
    {
        using LoopbackSource loopback = await LoopbackSource.OpenAsync("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n2\r\nabX\r\n0\r\n\r\n");
        await Assert.ThrowsAsync<InvalidDataException>(() => loopback.ReadAllAsync(8));
    }

    #endregion
}

/// <summary>
/// An <see cref="HttpSource"/> open on a loopback server that answers one request with fixed bytes and closes
/// </summary>
internal sealed class LoopbackSource : IDisposable
{
    #region Fields

    /// <summary>
    /// The server side
    /// </summary>
    private readonly TcpListener _listener;

    /// <summary>
    /// The answer of the server
    /// </summary>
    private readonly Task _serving;

    #endregion

    #region Constructor

    /// <summary>
    /// The source open on <paramref name="listener"/>
    /// </summary>
    /// <param name="listener">The server side</param>
    /// <param name="serving">The answer of the server</param>
    /// <param name="source">The open source</param>
    /// <param name="head">The response head it read</param>
    private LoopbackSource(TcpListener listener, Task serving, HttpSource source, ResponseHead head)
    {
        this._listener = listener;
        this._serving = serving;
        this.Source = source;
        this.Head = head;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Opens a source on a server that answers with <paramref name="response"/>
    /// </summary>
    /// <param name="response">The response, as ASCII</param>
    /// <returns>The open source</returns>
    public static Task<LoopbackSource> OpenAsync(string response) => OpenAsync(Encoding.ASCII.GetBytes(response));

    /// <summary>
    /// Opens a source on a server that answers with <paramref name="response"/>
    /// </summary>
    /// <param name="response">The response bytes</param>
    /// <returns>The open source</returns>
    public static async Task<LoopbackSource> OpenAsync(byte[] response)
    {
        TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Task serving = ServeAsync(listener, response);
        try
        {
            IPEndPoint endpoint = (IPEndPoint)listener.LocalEndpoint;
            (HttpSource source, ResponseHead head) = await HttpSource.OpenAsync(endpoint, "GET / HTTP/1.1\r\n\r\n"u8.ToArray(), CancellationToken.None);
            return new LoopbackSource(listener, serving, source, head);
        }
        catch
        {
            await serving;
            listener.Stop();
            throw;
        }
    }

    /// <summary>
    /// Reads the source to its end in reads of at most <paramref name="readBytes"/>
    /// </summary>
    /// <param name="readBytes">The most bytes of one read</param>
    /// <returns>The body read</returns>
    public async Task<byte[]> ReadAllAsync(int readBytes)
    {
        List<byte> body = new List<byte>();
        byte[] buffer = new byte[readBytes];
        while (true)
        {
            int count = await this.Source.ReadAsync(buffer);
            if (count == 0)
                break;
            body.AddRange(buffer.AsSpan(0, count).ToArray());
        }
        await this._serving;
        return [.. body];
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        this.Source.Dispose();
        this._listener.Stop();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Accepts one connection, reads its request through the blank line and answers with <paramref name="response"/>
    /// </summary>
    /// <param name="listener">The server side</param>
    /// <param name="response">The response bytes</param>
    private static async Task ServeAsync(TcpListener listener, byte[] response)
    {
        using Socket client = await listener.AcceptSocketAsync();
        List<byte> request = new List<byte>();
        byte[] buffer = new byte[256];
        while (request.Count < 4 || !request.Skip(request.Count - 4).SequenceEqual("\r\n\r\n"u8.ToArray()))
        {
            int count = await client.ReceiveAsync(buffer);
            if (count == 0)
                return;
            request.AddRange(buffer.AsSpan(0, count).ToArray());
        }
        await client.SendAsync(response);
        client.Shutdown(SocketShutdown.Send);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The open source
    /// </summary>
    public HttpSource Source { get; }

    /// <summary>
    /// The response head it read
    /// </summary>
    public ResponseHead Head { get; }

    #endregion
}
