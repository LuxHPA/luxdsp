// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;

namespace LuxDsp.Engine.Sources;

/// <summary>
/// A track whose bytes come from a stream its source hands over
/// </summary>
internal abstract class StreamSource : TrackSource
{
    #region Constructor

    /// <summary>
    /// A source that reads <paramref name="audio"/> and owns it
    /// </summary>
    /// <param name="audio">The bytes of the track</param>
    /// <param name="cancel">Stops every read</param>
    protected StreamSource(Stream audio, CancellationToken cancel)
        : base(CancellationTokenSource.CreateLinkedTokenSource(cancel))
    {
        this.Audio = audio;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override void Dispose()
    {
        this.Audio.Dispose();
        base.Dispose();
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    /// <exception cref="OperationCanceledException">The source was cancelled</exception>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    protected override async ValueTask<int> ReadNextAsync(Memory<byte> destination)
    {
        int count = await this.Audio.ReadAsync(destination, this.Interruption.Token);
        this.Transport.Add(count);
        return count;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The stream being read
    /// </summary>
    protected Stream Audio { get; set; }

    #endregion
}
