// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Control;

/// <summary>
/// The players a control keeps while something holds them, each under a key: the LuxDSP players attached to it, held by
/// their links, and the followed players, held by their handles. The control guards it with its lock.
/// </summary>
/// <typeparam name="T">What the control keeps of a player</typeparam>
public sealed class HeldPlayers<T> where T : class
{
    #region Fields

    /// <summary>
    /// The players and how many hold each, by key
    /// </summary>
    private readonly Dictionary<string, Holding> _held = new Dictionary<string, Holding>(StringComparer.Ordinal);

    #endregion

    #region Public methods

    /// <summary>
    /// The player under a key
    /// </summary>
    /// <param name="key">The key</param>
    /// <returns>The player; <see langword="null"/> when nothing holds one there</returns>
    public T? GetValueOrDefault(string key) => this._held.GetValueOrDefault(key)?.Player;

    /// <summary>
    /// Holds a player once more; it takes the place of another player under its key
    /// </summary>
    /// <param name="key">The key</param>
    /// <param name="player">The player</param>
    public void Hold(string key, T player)
    {
        Holding? holding = this._held.GetValueOrDefault(key);
        int holders = holding is not null && holding.Player.Equals(player) ? holding.Holders : 0;
        this._held[key] = new Holding(player, holders + 1);
    }

    /// <summary>
    /// Lets go of a player once: the last one that held it removes it, unless another player took its place
    /// </summary>
    /// <param name="key">The key</param>
    /// <param name="player">The player held</param>
    /// <returns>Whether the player was removed</returns>
    public bool Release(string key, T player)
    {
        Holding? holding = this._held.GetValueOrDefault(key);
        if (holding is null || !holding.Player.Equals(player))
            return false;

        if (holding.Holders == 1)
            return this._held.Remove(key);

        this._held[key] = holding with { Holders = holding.Holders - 1 };
        return false;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The keys of the players held
    /// </summary>
    public IReadOnlyCollection<string> Keys => this._held.Keys;

    /// <summary>
    /// The players held, by key
    /// </summary>
    public IEnumerable<KeyValuePair<string, T>> Players =>
        this._held.Select(entry => new KeyValuePair<string, T>(entry.Key, entry.Value.Player));

    #endregion

    #region Nested classes

    /// <summary>
    /// A player and how many hold it
    /// </summary>
    /// <param name="Player">The player</param>
    /// <param name="Holders">How many hold it</param>
    private sealed record Holding(T Player, int Holders);

    #endregion
}
