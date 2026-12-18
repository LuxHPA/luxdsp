// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.SlimProto;
using LuxDsp.Sources;
using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Net.Sockets;

namespace LuxDsp.Transports.SlimProto;

/// <summary>
/// Sends client frames to the server from a single writer task, fed by a queue bounded to <see cref="QueueFrames"/> frames.
/// The frames are encoded straight into an in-memory pipe that the task drains to the socket; a semaphore counts the
/// frames queued. A write error is published on <see cref="Failure"/> and closes the queue.
/// </summary>
internal sealed class SlimProtoWriter
{
    #region Constants

    /// <summary>
    /// Largest encoded client frame
    /// </summary>
    private const int MaxFrame = 8 * 1024;

    /// <summary>
    /// Opcode and payload length that precede every client frame payload
    /// </summary>
    private const int FrameHeader = 8;

    /// <summary>
    /// Frames the queue holds
    /// </summary>
    private const int QueueFrames = 32;

    #endregion

    #region Static fields

    /// <summary>
    /// Limit for writing one frame
    /// </summary>
    private static readonly TimeSpan s_writeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Time the writer has at shutdown to send the frames still queued before it is aborted
    /// </summary>
    private static readonly TimeSpan s_shutdownTimeout = TimeSpan.FromSeconds(2);

    #endregion

    #region Fields

    /// <summary>
    /// The socket the frames go to; the session disposes it
    /// </summary>
    private readonly Socket _socket;

    /// <summary>
    /// The queued frames. The writer never waits for room: the semaphore bounds the queue, so a flush completes at
    /// once. The writer task resumes inline on the flush that wakes it, so queueing a frame schedules no work item;
    /// it runs up to its next pending wait, usually a socket send that the kernel takes at once.
    /// </summary>
    private readonly Pipe _frames = new Pipe(new PipeOptions(readerScheduler: PipeScheduler.Inline, pauseWriterThreshold: 0, useSynchronizationContext: false));

    /// <summary>
    /// Free room in the queue, in frames
    /// </summary>
    private readonly SemaphoreSlim _room = new SemaphoreSlim(QueueFrames);

    /// <summary>
    /// Serializes the encoding of frames into <see cref="_frames"/>: the command reader answers the server while the engine
    /// reports
    /// </summary>
    private readonly Lock _gate = new Lock();

    /// <summary>
    /// Stops the writer once it has sent the frames queued
    /// </summary>
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();

    /// <summary>
    /// Aborts the frame being written, once the shutdown time has run out
    /// </summary>
    private readonly CancellationTokenSource _abort = new CancellationTokenSource();

    /// <summary>
    /// The writer task
    /// </summary>
    private readonly Task _task;

    /// <summary>
    /// Whether the writer task has ended: nothing more can be queued
    /// </summary>
    private volatile bool _closed;

    #endregion

    #region Constructor

    /// <summary>
    /// Starts the writer task on <paramref name="socket"/>
    /// </summary>
    /// <param name="socket">The connected socket</param>
    public SlimProtoWriter(Socket socket)
    {
        this._socket = socket;
        this._task = Task.Run(this.WriteAsync);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Queues <paramref name="message"/> without waiting
    /// </summary>
    /// <param name="message">The frame to send</param>
    /// <exception cref="SlimProtoError">The message cannot be encoded</exception>
    /// <exception cref="InvalidOperationException">The writer has ended, or the queue is full</exception>
    public void Send(ClientMessage message)
    {
        // Encoding errors come first: the message is checked before it takes room in the queue
        message.EncodedLength(MaxFrame - FrameHeader);
        lock (this._gate)
        {
            if (this._closed)
                throw new InvalidOperationException("server writer is closed");

            if (!this._room.Wait(0))
                throw new InvalidOperationException("server writer queue is full");

            this.Queue(message);
        }
    }

    /// <summary>
    /// Waits for room in the queue for one frame, which <see cref="SendReserved"/> then takes
    /// </summary>
    /// <param name="cancellation">Abandons the wait</param>
    /// <returns>A task that completes once the room is taken</returns>
    /// <exception cref="InvalidOperationException">The writer has ended</exception>
    public async ValueTask ReserveAsync(CancellationToken cancellation)
    {
        if (!this._closed)
            await this._room.WaitAsync(cancellation);

        // The end of the writer frees room for every waiter, which then finds the queue closed
        if (this._closed)
            throw new InvalidOperationException("server writer is closed while reserving STAT capacity");
    }

    /// <summary>
    /// Queues <paramref name="message"/> into the room reserved by <see cref="ReserveAsync"/>. Once the writer has
    /// ended the frame is dropped.
    /// </summary>
    /// <param name="message">The frame to send</param>
    /// <exception cref="SlimProtoError">The message cannot be encoded</exception>
    public void SendReserved(ClientMessage message)
    {
        lock (this._gate)
        {
            if (!this._closed)
                this.Queue(message);
        }
    }

    /// <summary>
    /// Stops the writer after the frames still queued, waiting at most two seconds for them; past that the write
    /// in progress is aborted and the rest is dropped
    /// </summary>
    /// <returns>A task that completes once the writer task has ended</returns>
    public async Task ShutdownAsync()
    {
        await this._stop.CancelAsync();
        try
        {
            await this._task.WaitAsync(s_shutdownTimeout);
        }
        catch (TimeoutException)
        {
            await this._abort.CancelAsync();
            await this._task;
        }

        lock (this._gate)
        {
            this._frames.Writer.Complete();
        }

        this._stop.Dispose();
        this._abort.Dispose();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Encodes <paramref name="message"/> into the queue and makes it visible to the writer task
    /// </summary>
    /// <param name="message">The frame to queue</param>
    /// <remarks>Called under <see cref="_gate"/>, with room taken for the frame</remarks>
    private void Queue(ClientMessage message)
    {
        message.Write(this._frames.Writer, MaxFrame - FrameHeader);
        // Without a pause threshold the flush never waits
        this._frames.Writer.FlushAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Drains the queue to the socket, one frame at a time, until stopped with the queue empty or until a write fails.
    /// Then closes the queue and the sending side of the socket, and publishes the failure.
    /// </summary>
    /// <returns>A task that completes once the writer has ended</returns>
    private async Task WriteAsync()
    {
        PipeReader frames = this._frames.Reader;
        // One timeout source serves every frame; it is replaced only when it fires after a write completed
        CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(this._abort.Token);
        string? failure = null;

        try
        {
            while (true)
            {
                ReadResult result;
                bool stopping = false;

                try
                {
                    result = await frames.ReadAsync(this._stop.Token);
                }
                catch (OperationCanceledException)
                {
                    // Once stopped, the frames still queued are sent, then the writer ends
                    if (!frames.TryRead(out result))
                        return;

                    stopping = true;
                }

                // Each frame is encoded into one contiguous span, so every segment holds whole frames
                foreach (ReadOnlyMemory<byte> segment in result.Buffer)
                {
                    ReadOnlyMemory<byte> rest = segment;
                    while (!rest.IsEmpty)
                    {
                        int length = FrameHeader + (int)BinaryPrimitives.ReadUInt32BigEndian(rest.Span.Slice(4));
                        ReadOnlyMemory<byte> frame = rest.Slice(0, length);

                        rest = rest.Slice(length);
                        // The frame has left the queue
                        this._room.Release();
                        timeout = await this.SendFrameAsync(frame, timeout);
                    }
                }

                frames.AdvanceTo(result.Buffer.End);
                if (stopping)
                    return;
            }
        }
        catch (Exception error)
        {
            // An aborted write reports nothing: the session is closing
            if (!this._abort.IsCancellationRequested)
                failure = error.Message;
        }
        finally
        {
            timeout.Dispose();
            lock (this._gate)
            {
                this._closed = true;
            }

            // Every waiter for room wakes up and finds the queue closed
            this._room.Release(QueueFrames);
            await frames.CompleteAsync();
            try
            {
                this._socket.Shutdown(SocketShutdown.Send);
            }
            catch (SocketException)
            {
                // The connection is already gone: there is no sending side left to end
            }

            if (failure is not null)
                this.Failure.Publish(failure);
        }
    }

    /// <summary>
    /// Sends <paramref name="frame"/> to the socket within <see cref="s_writeTimeout"/>
    /// </summary>
    /// <param name="frame">The encoded frame</param>
    /// <param name="timeout">The timeout source of the frames, linked to the abort</param>
    /// <returns>The timeout source for the next frame: the same one, or a new one when it fired after the write completed</returns>
    /// <exception cref="TimeoutException">The frame was not written in time</exception>
    /// <exception cref="IOException">The server closed the connection during the write</exception>
    private async Task<CancellationTokenSource> SendFrameAsync(ReadOnlyMemory<byte> frame, CancellationTokenSource timeout)
    {
        ReadOnlyMemory<byte> rest = frame;

        timeout.CancelAfter(s_writeTimeout);
        try
        {
            while (!rest.IsEmpty)
            {
                int count = await this._socket.SendAsync(rest, SocketFlags.None, timeout.Token);
                if (count == 0)
                    throw new IOException("server connection closed during write");

                rest = rest.Slice(count);
            }
        }
        catch (OperationCanceledException)
        {
            if (this._abort.IsCancellationRequested)
                throw;

            throw new TimeoutException("server frame write timed out");
        }

        if (timeout.TryReset())
            return timeout;

        timeout.Dispose();
        return CancellationTokenSource.CreateLinkedTokenSource(this._abort.Token);
    }

    #endregion

    #region Properties

    /// <summary>
    /// Becomes the reason when writing to the server fails
    /// </summary>
    public Watch<string?> Failure { get; } = new Watch<string?>(null);

    #endregion
}
