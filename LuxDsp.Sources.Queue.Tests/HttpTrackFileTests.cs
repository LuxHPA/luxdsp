// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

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
        HttpTrackFile track = new HttpTrackFile(
            http, () => new HttpRequestMessage(HttpMethod.Get, "http://server/file"));
        TrackFileStream opened = await track.OpenAsync(offset, CancellationToken.None);
        Assert.Equal((offset, 200), (opened.Offset, opened.Length));
        using MemoryStream read = new MemoryStream();
        await opened.Audio.CopyToAsync(read);
        Assert.Equal(file[offset..], read.ToArray());
        Assert.True(server.Refused);
    }

    /// <summary>
    /// A message of the server is not played as a file
    /// </summary>
    [Fact]
    public async Task AMessageIsNotAFile()
    {
        using HttpClient http = new HttpClient(new DroppingServer([1]) { Type = "application/json" });
        HttpTrackFile track = new HttpTrackFile(
            http, () => new HttpRequestMessage(HttpMethod.Get, "http://server/file"));
        await Assert.ThrowsAsync<InvalidDataException>(() => track.OpenAsync(0, CancellationToken.None));
    }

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
