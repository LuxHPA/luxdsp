// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.RoonBroker.Raat;

namespace LuxDsp.Transports.Raat;

/// <summary>
/// The audio of a RAAT stream from a sample on, as the engine reads it. Samples that are not there shortly before they
/// must be heard are silence, so that the next ones keep their instant. The Core does not say where the audio ends: it
/// stops the playback, and until then the silence carries the last samples through the chain.
/// </summary>
internal sealed class RaatAudio : Stream
{
    #region Static fields

    /// <summary>
    /// How long before it must be heard a missing sample becomes silence: more than the output the engine wants ready
    /// before it starts, less than the seconds the Core sends ahead
    /// </summary>
    private static readonly TimeSpan s_margin = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How often a wait looks again at the instant of its sample, which a pause moves
    /// </summary>
    private static readonly TimeSpan s_interval = TimeSpan.FromMilliseconds(200);

    #endregion

    #region Fields

    /// <summary>
    /// The stream of the Core
    /// </summary>
    private readonly RaatStream _stream;

    /// <summary>
    /// How long until a sample must be heard, <see langword="null"/> in pause
    /// </summary>
    private readonly Func<long, TimeSpan?> _untilHeard;

    /// <summary>
    /// The next sample to read
    /// </summary>
    private long _sample;

    /// <summary>
    /// The samples given as silence since the last one of the Core
    /// </summary>
    private long _missing;

    #endregion

    #region Constructor

    /// <summary>
    /// The audio of <paramref name="stream"/> from <paramref name="sample"/> on
    /// </summary>
    /// <param name="stream">The stream of the Core</param>
    /// <param name="sample">The first sample</param>
    /// <param name="untilHeard">How long until a sample must be heard, <see langword="null"/> in pause</param>
    public RaatAudio(RaatStream stream, long sample, Func<long, TimeSpan?> untilHeard)
    {
        this._stream = stream;
        this._sample = sample;
        this._untilHeard = untilHeard;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        RaatFormat format = this._stream.Format;
        while (true)
        {
            TimeSpan wait = (this._untilHeard(this._sample) - s_margin) ?? s_interval;
            if (wait <= TimeSpan.Zero && !this._stream.Holds(this._sample))
            {
                long due = (long)(-wait.TotalSeconds * format.SampleRate / format.FrameSamples) + 1;
                int frames = (int)Math.Min(due, buffer.Length / format.FrameBytes);
                buffer.Span.Slice(0, frames * format.FrameBytes).Fill(format.Silence);
                this._sample += (long)frames * format.FrameSamples;
                this._missing += (long)frames * format.FrameSamples;
                return frames * format.FrameBytes;
            }

            using CancellationTokenSource interval = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            interval.CancelAfter(wait > TimeSpan.Zero && wait < s_interval ? wait : s_interval);
            try
            {
                int count = await this._stream.ReadAsync(this._sample, buffer, interval.Token);
                this._sample += count / format.FrameBytes * format.FrameSamples;
                // Audio after silence: the silence was a hole and not the end
                if (this._missing > 0)
                    this._stream.AddDropout(this._missing);
                this._missing = 0;
                return count;
            }
            catch (OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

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
