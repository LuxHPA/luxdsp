// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Runtime.CompilerServices;

namespace LuxDsp.Engine.Sources;

/// <summary>
/// A track whose bytes the music server sends on its own, through the stream its transport hands over
/// </summary>
internal sealed class PushedSource : TrackSource
{
    #region Fields

    /// <summary>
    /// The bytes of the track
    /// </summary>
    private readonly Stream _audio;

    #endregion

    #region Constructor

    /// <summary>
    /// A source that reads <paramref name="audio"/> and owns it
    /// </summary>
    /// <param name="audio">The bytes of the track</param>
    /// <param name="cancel">Stops every read</param>
    public PushedSource(Stream audio, CancellationToken cancel)
        : base(CancellationTokenSource.CreateLinkedTokenSource(cancel))
    {
        this._audio = audio;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public override void Dispose()
    {
        this._audio.Dispose();
        base.Dispose();
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    /// <exception cref="OperationCanceledException">The source was cancelled</exception>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    protected override async ValueTask<int> ReadNextAsync(Memory<byte> destination)
    {
        int count = await this._audio.ReadAsync(destination, this.Interruption.Token);
        this.Transport.Add(count);
        return count;
    }

    #endregion
}
