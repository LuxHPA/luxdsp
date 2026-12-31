// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources.Queue;

/// <summary>
/// The bytes of a file over connections that can drop: a file goes on from the byte it had reached, which a server that
/// ignores offsets sends again from the first one, and a live stream from what the server sends now. The connection is
/// tried again as <see cref="ServerWait"/> does.
/// </summary>
/// <param name="open">Opens the file at a byte</param>
/// <param name="opened">The first connection</param>
/// <param name="live">Whether it is a live stream, which has no earlier byte to go on from</param>
internal sealed class ResumingStream(
    Func<long, CancellationToken, Task<TrackFileStream>> open, TrackFileStream opened, bool live) : Stream
{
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
    /// The bytes before <see cref="_position"/> the connection sends again
    /// </summary>
    private long _repeated;

    /// <summary>
    /// The wait for the server while the connection is dropped
    /// </summary>
    private readonly ServerWait _wait = new ServerWait();

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (true)
        {
            using CancellationTokenSource silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // A connection silent for as long as a server is waited for counts as dropped
            silence.CancelAfter(ServerWait.Patience);
            try
            {
                // What the connection repeats goes in the same buffer, which the next read writes over
                Memory<byte> read = this._repeated > 0
                    ? buffer[..(int)Math.Min(buffer.Length, this._repeated)]
                    : buffer;
                int count = await this._connection.ReadAsync(read, silence.Token);
                if (count == 0 && !buffer.IsEmpty && (this._repeated > 0 || this._position < opened.Length))
                    throw new EndOfStreamException(
                        $"the file ended at byte {this._position - this._repeated} of {opened.Length}");

                if (this._repeated > 0 && count > 0)
                {
                    this._repeated -= count;
                    continue;
                }

                this._position += count;
                this._wait.Reset();
                return count;
            }
            catch (Exception error)
            {
                if (cancellationToken.IsCancellationRequested || this._wait.IsOver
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
        TrackFileStream resumed = await this._wait.OpenAsync(
            cancellation => open(live ? 0 : this._position, cancellation), cancellationToken);
        this._connection = resumed.Audio;
        if (live)
            return;

        if (resumed.Offset > this._position || (opened.Length is not null && resumed.Length != opened.Length))
            throw new InvalidDataException($"the server does not go on with the file from byte {this._position}");

        this._repeated = this._position - resumed.Offset;
    }

    #endregion

    #region Properties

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
