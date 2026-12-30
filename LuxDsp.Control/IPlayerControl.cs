// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources;

namespace LuxDsp.Control;

/// <summary>
/// The control of the music server of a source: the players of the music server in the unified model, their commands,
/// its library and the links of the LuxDSP players. A control starts connecting when its provider starts it and keeps
/// connecting until it is disposed; its members are safe to call from any thread. The requests fail with
/// <see cref="ControlException"/>.
/// </summary>
public interface IPlayerControl : IMusicLibrary, IAsyncDisposable
{
    /// <summary>
    /// What the control offers beyond the common player
    /// </summary>
    ControlCapabilities Capabilities { get; }

    /// <summary>
    /// The state of the connection to the music server, published at each change
    /// </summary>
    Watch<ControlState> State { get; }

    /// <summary>
    /// The LuxDSP players the music server lists, published at each change
    /// </summary>
    Watch<IReadOnlyList<PlayerEntry>> Players { get; }

    /// <summary>
    /// Follows <paramref name="playerId"/> until the returned handle is disposed: while at least one handle is open,
    /// the control keeps <see cref="Snapshot"/> of the player current and raises <see cref="PlayerChanged"/> at each
    /// change
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <returns>The handle that stops following when disposed</returns>
    IDisposable Follow(string playerId);

    /// <summary>
    /// Raised with the id of a followed player whose snapshot changed
    /// </summary>
    event Action<string>? PlayerChanged;

    /// <summary>
    /// What a followed player shows now
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <returns>The snapshot, or <see langword="null"/> before the music server told the state of the player</returns>
    PlayerSnapshot? Snapshot(string playerId);

    /// <summary>
    /// A page of the queue of a player
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="offset">The index of the first item</param>
    /// <param name="count">Most items returned</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The page</returns>
    Task<QueuePage> GetQueueAsync(string playerId, int offset, int count, CancellationToken cancellationToken);

    /// <summary>
    /// Sends a command to a player
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="command">The command</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>A task that completes once the music server took the command</returns>
    Task ExecuteAsync(string playerId, PlayerCommand command, CancellationToken cancellationToken);

    /// <summary>
    /// Plays an item of the library, of the favorites or of an online service on a player
    /// </summary>
    /// <param name="playerId">The id of the player</param>
    /// <param name="play">The item and the action</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>What the interface does next and what the music server says about the action</returns>
    /// <exception cref="ControlException">The music server refuses the action, with its message</exception>
    Task<PlayResult> PlayAsync(string playerId, ItemPlay play, CancellationToken cancellationToken);

    /// <summary>
    /// Makes a LuxDSP player known to the control, which finds it on the music server by its identity and takes the
    /// volumes it takes on its device
    /// </summary>
    /// <param name="player">The player</param>
    /// <returns>The link of the player, disposed when the player leaves the control</returns>
    IPlayerLink Attach(PlayerIdentity player);
}
