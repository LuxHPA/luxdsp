// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Net;
using System.Net.Http.Headers;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// The file of a track on a music server that sends it over HTTP, or an internet station. A connection that drops goes
/// on from the byte it had reached, and a server that is away is waited for, as <see cref="ServerWait"/> does.
/// </summary>
/// <param name="http">The client the requests go through; its timeout runs up to the head of each answer</param>
/// <param name="request">Creates the request of the whole file, asking a server for its address where needed</param>
public sealed class HttpTrackFile(
    HttpClient http, Func<CancellationToken, Task<HttpRequestMessage>> request) : ITrackFile
{
    #region Constructor

    /// <summary>
    /// A file whose request needs nothing from a server
    /// </summary>
    /// <param name="http">The client the requests go through; its timeout runs up to the head of each answer</param>
    /// <param name="request">Creates the request of the whole file</param>
    public HttpTrackFile(HttpClient http, Func<HttpRequestMessage> request)
        : this(http, _ => Task.FromResult(request()))
    {
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    /// <exception cref="HttpRequestException">The server cannot be reached or refused the file</exception>
    /// <exception cref="InvalidDataException">The server answered with a message instead of a file</exception>
    public async Task<TrackFileStream> OpenAsync(long offset, CancellationToken cancellation)
    {
        TrackFileStream opened = await new ServerWait().OpenAsync(
            abandoned => this.RequestAsync(offset, abandoned), cancellation);
        return opened with { Audio = new ResumingStream(this.RequestAsync, opened) };
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Asks for the file from a byte
    /// </summary>
    /// <param name="offset">The byte</param>
    /// <param name="cancellation">Abandons the request</param>
    /// <returns>What the server sends, up to the end of the file or of the connection</returns>
    private async Task<TrackFileStream> RequestAsync(long offset, CancellationToken cancellation)
    {
        using HttpRequestMessage message = await request(cancellation);
        if (offset > 0)
            message.Headers.Range = new RangeHeaderValue(offset, null);

        HttpResponseMessage response = await http.SendAsync(
            message, HttpCompletionOption.ResponseHeadersRead, cancellation);
        try
        {
            HttpContentHeaders head = response.Content.Headers;
            if (offset > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                response.Dispose();
                return new TrackFileStream(Stream.Null, offset, head.ContentRange?.Length);
            }

            response.EnsureSuccessStatusCode();
            string? type = head.ContentType?.MediaType;
            if (type is not null && (type.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
                || type.Equals("application/json", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"the server answered with {type} instead of a file");

            Stream audio = await response.Content.ReadAsStreamAsync(cancellation);
            return response.StatusCode == HttpStatusCode.PartialContent
                ? new TrackFileStream(audio, head.ContentRange?.From ?? offset, head.ContentRange?.Length)
                : new TrackFileStream(audio, 0, head.ContentLength);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    #endregion
}
