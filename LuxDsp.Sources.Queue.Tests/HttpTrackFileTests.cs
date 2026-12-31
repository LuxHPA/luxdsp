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
    /// early or breaks it, and while it is away
    /// </summary>
    /// <param name="offset">The byte the file is opened at</param>
    [Theory]
    [InlineData(0)]
    [InlineData(37)]
    public async Task ADroppedFileGoesOnWhereItWas(int offset)
    {
        byte[] file = [.. Enumerable.Range(0, 200).Select(value => (byte)value)];
        DroppingServer server = new DroppingServer(file);
        using HttpClient http = new HttpClient(server);
        HttpTrackFile track = FileOf(http);
        TrackFileStream opened = await track.OpenAsync(offset, CancellationToken.None);
        Assert.Equal((offset, 200), (opened.Offset, opened.Length));
        using MemoryStream read = new MemoryStream();
        await opened.Audio.CopyToAsync(read);
        Assert.Equal(file[offset..], read.ToArray());
        Assert.True(server.Refused);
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
/// A server that sends 50 bytes on each connection, then closes it or breaks it by turns, and refuses the second one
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

        int from = (int)(request.Headers.Range?.Ranges.Single().From ?? 0);
        byte[] part = file[from..Math.Min(file.Length, from + 50)];
        HttpResponseMessage response = new HttpResponseMessage(
            from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
        {
            Content = new StreamContent(this._connections % 2 == 0 ? new MemoryStream(part) : new BreakingStream(part)),
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(this.Type);
        response.Content.Headers.ContentLength = file.Length - from;
        if (from > 0)
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, file.Length - 1, file.Length);
        return Task.FromResult(response);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The type of the content
    /// </summary>
    public string Type { get; init; } = "audio/flac";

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
