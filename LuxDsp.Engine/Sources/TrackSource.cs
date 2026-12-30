// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Engine.Sources;

/// <summary>
/// The opened source of a track
/// </summary>
/// <param name="Source">The source, positioned at the audio</param>
/// <param name="Head">The response head of an HTTP source; <see langword="null"/> for a pushed one</param>
internal sealed record OpenedTrackSource(TrackSource Source, ResponseHead? Head);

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
/// The bytes of a track, whichever way they arrive
/// </summary>
internal abstract class TrackSource : IDisposable
{
    #region Constructor

    /// <summary>
    /// A source whose reads <paramref name="interruption"/> ends
    /// </summary>
    /// <param name="interruption">Ends the reads; the source owns it</param>
    protected TrackSource(CancellationTokenSource interruption)
    {
        this.Interruption = interruption;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Reads audio bytes into <paramref name="destination"/>
    /// </summary>
    /// <param name="destination">Where the bytes go</param>
    /// <returns>The bytes read; 0 at the end of the audio</returns>
    public abstract ValueTask<int> ReadAsync(Memory<byte> destination);

    /// <summary>
    /// Ends the read in progress and every later one: a reader that stops the source from another task does not wait
    /// for the next bytes
    /// </summary>
    public void Abort() => this.Interruption.Cancel();

    /// <inheritdoc/>
    public virtual void Dispose() => this.Interruption.Dispose();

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
    /// Ends the reads when cancelled
    /// </summary>
    protected CancellationTokenSource Interruption { get; }

    #endregion
}
