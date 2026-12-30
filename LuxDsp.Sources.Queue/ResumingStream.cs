// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Common;
using System.Diagnostics;
using System.Net;

namespace LuxDsp.Sources.Queue;

/// <summary>
/// The bytes of a file over connections that can drop: a file goes on from the byte it had reached, a station, which
/// has no length, from what it sends now. The connection is tried again until the server has been away for
/// <see cref="s_patience"/>.
/// </summary>
/// <param name="open">Opens the file at a byte</param>
/// <param name="opened">The first connection</param>
internal sealed class ResumingStream(
    Func<long, CancellationToken, Task<TrackFileStream>> open, TrackFileStream opened) : Stream
{
    #region Static fields

    /// <summary>
    /// The longest a server that restarts is waited for, and the longest silence of a connection that counts as open
    /// </summary>
    private static readonly TimeSpan s_patience = TimeSpan.FromSeconds(30);

    #endregion

    #region Fields

    /// <summary>
    /// The current connection
    /// </summary>
    private Stream _connection = opened.Audio;

    /// <summary>
    /// The byte of the file the next read begins at
    /// </summary>
    private long _position = opened.Offset;

    /// <summary>
    /// The waits between the connections tried
    /// </summary>
    private readonly ExponentialBackoff _backoff =
        new ExponentialBackoff(TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(4));

    /// <summary>
    /// When the connection dropped; <see langword="null"/> while bytes arrive
    /// </summary>
    private long? _dropped;

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            using CancellationTokenSource silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            silence.CancelAfter(s_patience);
            try
            {
                int count = await this._connection.ReadAsync(buffer, silence.Token);
                if (count == 0 && !buffer.IsEmpty && this._position < opened.Length)
                    throw new EndOfStreamException($"the file ended at byte {this._position} of {opened.Length}");

                this._position += count;
                this._dropped = null;
                this._backoff.Reset();
                return count;
            }
            catch (Exception error)
            {
                if (cancellationToken.IsCancellationRequested || this.GaveUp
                    || !(error is IOException || error is OperationCanceledException))
                    throw;
                // The connection broke after the last byte: the file is whole
                if (this._position == opened.Length)
                    return 0;
            }

            await this.ResumeAsync(cancellationToken);
        }
    }

    /// <inheritdoc/>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        this.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc/>
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc/>
    public override void Flush()
    {
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
            this._connection.Dispose();
        base.Dispose(disposing);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Opens the file again where the connection dropped
    /// </summary>
    /// <param name="cancellationToken">Abandons the opening</param>
    /// <exception cref="InvalidDataException">The server does not go on with the same file</exception>
    private async Task ResumeAsync(CancellationToken cancellationToken)
    {
        this._connection.Dispose();
        while (true)
        {
            if (this._dropped is null)
                this._dropped = Stopwatch.GetTimestamp();
            else
                await this._backoff.WaitAsync(cancellationToken);

            try
            {
                TrackFileStream resumed = await open(opened.Length is null ? 0 : this._position, cancellationToken);
                this._connection = resumed.Audio;
                if (opened.Length is not null && (resumed.Offset != this._position || resumed.Length != opened.Length))
                    throw new InvalidDataException(
                        $"the server does not go on with the file from byte {this._position}");
                return;
            }
            catch (Exception error)
            {
                bool away = error is HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError }
                            || error is OperationCanceledException;
                if (!away || cancellationToken.IsCancellationRequested || this.GaveUp)
                    throw;
            }
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// Whether the server has been away for longer than it is waited for
    /// </summary>
    private bool GaveUp => this._dropped is long dropped && Stopwatch.GetElapsedTime(dropped) > s_patience;

    /// <inheritdoc/>
    public override bool CanRead => true;

    /// <inheritdoc/>
    public override bool CanSeek => false;

    /// <inheritdoc/>
    public override bool CanWrite => false;

    /// <inheritdoc/>
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc/>
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    #endregion
}
