// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Sources;

/// <summary>
/// A player in a source as the stream it opens and the link of the control of the music server, released together
/// </summary>
public sealed class SourcePlayer : ISourcePlayer
{
    #region Fields

    /// <summary>
    /// Opens a session of the stream of the player
    /// </summary>
    private readonly Func<CancellationToken, Task<Session>> _connect;

    /// <summary>
    /// The player in the control of the music server; <see langword="null"/> without a control
    /// </summary>
    private readonly IPlayerLink? _link;

    #endregion

    #region Constructor

    /// <summary>
    /// The player whose sessions <paramref name="connect"/> opens and whose levels go back through
    /// <paramref name="link"/>
    /// </summary>
    /// <param name="connect">Opens a session of the stream of the player</param>
    /// <param name="link">The player in the control of the music server, released with this player; none without a control</param>
    public SourcePlayer(Func<CancellationToken, Task<Session>> connect, IPlayerLink? link)
    {
        this._connect = connect;
        this._link = link;
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public Task<Session> ConnectAsync(CancellationToken cancellation) => this._connect(cancellation);

    /// <inheritdoc/>
    public void Dispose() => this._link?.Dispose();

    #endregion

    #region Properties

    /// <inheritdoc/>
    public IVolumeReturn? VolumeReturn => this._link;

    #endregion
}
