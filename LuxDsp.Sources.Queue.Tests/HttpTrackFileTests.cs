// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Net;
using System.Net.Http.Headers;

namespace LuxDsp.Sources.Queue.Tests;

/// <summary>
/// The file of a track over connections that drop
/// </summary>
public sealed class HttpTrackFileTests
{
    #region Public methods

    /// <summary>
    /// A file whose connection drops goes on from the byte it had reached, whether the server closes the connection
    /// early or breaks it, and while it is away; also from a server that sends the whole file again or tells no length
    /// </summary>
    /// <param name="offset">The byte the file is opened at</param>
    /// <param name="ranges">Whether the server sends a file from any byte</param>
    /// <param name="length">The length the server tells, if any</param>
    [Theory]
    [InlineData(0, true, 200)]
    [InlineData(37, true, 200)]
    [InlineData(0, false, 200)]
    [InlineData(0, true, null)]
    [InlineData(0, false, null)]
    public async Task ADroppedFileGoesOnWhereItWas(int offset, bool ranges, int? length)
    {
        byte[] file = [.. Enumerable.Range(0, 200).Select(value => (byte)value)];
        DroppingServer server = new DroppingServer(file) { Ranges = ranges, TellsLength = length is not null };
        using HttpClient http = new HttpClient(server);
        HttpTrackFile track = FileOf(http);
        TrackFileStream opened = await track.OpenAsync(offset, CancellationToken.None);
        Assert.Equal((offset, length), (opened.Offset, opened.Length));
        using MemoryStream read = new MemoryStream();
        await opened.Audio.CopyToAsync(read);
        Assert.Equal(file[offset..], read.ToArray());
        Assert.True(server.Refused);
    }

    /// <summary>
    /// A station whose connection breaks goes on from what it sends now, without asking for a byte
    /// </summary>
    [Fact]
    public async Task ADroppedStationGoesOnFromNow()
    {
        DroppingServer server = new DroppingServer([.. Enumerable.Range(0, 200).Select(value => (byte)value)])
        {
            TellsLength = false,
        };
        using HttpClient http = new HttpClient(server);
        HttpTrackFile station = new HttpTrackFile(
            http, _ => Task.FromResult(new HttpRequestMessage(HttpMethod.Get, "http://server/live")), null, true);
        TrackFileStream opened = await station.OpenAsync(0, CancellationToken.None);
        byte[] heard = new byte[100];
        await opened.Audio.ReadExactlyAsync(heard);
        Assert.Equal(heard[..50], heard[50..]);
    }

    /// <summary>
    /// A file opens once its server is back, also when a proxy tells meanwhile that there is no file; a refusal of the
    /// server is told at once
    /// </summary>
    [Fact]
    public async Task AServerThatIsAwayIsWaitedFor()
    {
        AnsweringServer server = new AnsweringServer(
            null, HttpStatusCode.BadGateway, HttpStatusCode.NotFound, HttpStatusCode.OK);
        using HttpClient http = new HttpClient(server);
        bool away = true;
        HttpTrackFile track = FileOf(http, _ =>
        {
            if (!away)
                return Task.CompletedTask;
            away = false;
            throw new ControlException(ControlErrorKind.NotFound, "the proxy has nothing here");
        });
        Assert.Equal(1, (await track.OpenAsync(0, CancellationToken.None)).Length);

        server.Answers.Enqueue(HttpStatusCode.NotFound);
        HttpRequestException refused = await Assert.ThrowsAsync<HttpRequestException>(
            () => track.OpenAsync(0, CancellationToken.None));
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    /// <summary>
    /// The wait for a server ends with the command that no longer wants the track
    /// </summary>
    [Fact]
    public async Task TheWaitForAServerCanBeAbandoned()
    {
        using HttpClient http = new HttpClient(new AnsweringServer(null, null, null, null, null, null));
        HttpTrackFile track = FileOf(http);
        using CancellationTokenSource stop = new CancellationTokenSource();
        Task<TrackFileStream> opening = track.OpenAsync(0, stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>
    /// A message of the server is not played as a file
    /// </summary>
    [Fact]
    public async Task AMessageIsNotAFile()
    {
        using HttpClient http = new HttpClient(new DroppingServer([1]) { Type = "application/json" });
        HttpTrackFile track = FileOf(http);
        await Assert.ThrowsAsync<InvalidDataException>(() => track.OpenAsync(0, CancellationToken.None));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The file of a server
    /// </summary>
    /// <param name="http">The client of the server</param>
    /// <param name="check">Checks that the server answers; <see langword="null"/> when it always does</param>
    /// <returns>The file</returns>
    private static HttpTrackFile FileOf(HttpClient http, Func<CancellationToken, Task>? check = null) =>
        new HttpTrackFile(
            http,
            () => new HttpRequestMessage(HttpMethod.Get, "http://server/file"),
            check ?? (_ => Task.CompletedTask));

    #endregion
}

/// <summary>
/// A server that breaks its connections, or closes them by turns when it tells the length of the file, and refuses the
/// second one. Each connection sends 50 bytes, and one more part of the file than the last where it cannot begin
/// further on.
/// </summary>
/// <param name="file">The file it serves</param>
internal sealed class DroppingServer(byte[] file) : HttpMessageHandler
{
    #region Fields

    /// <summary>
    /// The connections so far
    /// </summary>
    private int _connections;

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        this._connections++;
        if (this._connections == 2)
        {
            this.Refused = true;
            throw new HttpRequestException("connection refused");
        }

        int from = this.Ranges ? (int)(request.Headers.Range?.Ranges.Single().From ?? 0) : 0;
        int sent = this.Ranges ? 50 : 50 * this._connections;
        byte[] part = file[from..Math.Min(file.Length, from + sent)];
        bool closes = from + part.Length == file.Length || (this.TellsLength && this._connections % 2 == 0);
        HttpResponseMessage response = new HttpResponseMessage(
            from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
        {
            Content = new StreamContent(closes ? new MemoryStream(part) : new BreakingStream(part)),
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(this.Type);
        response.Content.Headers.ContentLength = this.TellsLength ? file.Length - from : null;
        if (from > 0)
            response.Content.Headers.ContentRange = this.TellsLength
                ? new ContentRangeHeaderValue(from, file.Length - 1, file.Length)
                : new ContentRangeHeaderValue(from, file.Length - 1);
        return Task.FromResult(response);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The type of the content
    /// </summary>
    public string Type { get; init; } = "audio/flac";

    /// <summary>
    /// Whether it sends the file from any byte
    /// </summary>
    public bool Ranges { get; init; } = true;

    /// <summary>
    /// Whether it tells the length of the file
    /// </summary>
    public bool TellsLength { get; init; } = true;

    /// <summary>
    /// Whether a connection was refused
    /// </summary>
    public bool Refused { get; private set; }

    #endregion
}

/// <summary>
/// A server that gives an answer to each request, in order, with a file of one byte
/// </summary>
/// <param name="answers">The status of each answer; <see langword="null"/> to refuse the connection</param>
internal sealed class AnsweringServer(params HttpStatusCode?[] answers) : HttpMessageHandler
{
    #region Protected methods

    /// <inheritdoc/>
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken) =>
        this.Answers.Dequeue() is HttpStatusCode status
            ? Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent([1]) })
            : throw new HttpRequestException("connection refused");

    #endregion

    #region Properties

    /// <summary>
    /// The answers left
    /// </summary>
    public Queue<HttpStatusCode?> Answers { get; } = new Queue<HttpStatusCode?>(answers);

    #endregion
}

/// <summary>
/// The bytes of a connection that breaks instead of ending
/// </summary>
/// <param name="part">The bytes</param>
internal sealed class BreakingStream(byte[] part) : MemoryStream(part)
{
    #region Public methods

    /// <inheritdoc/>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int count = await base.ReadAsync(buffer, cancellationToken);
        return count > 0 ? count : throw new IOException("connection reset");
    }

    #endregion
}
