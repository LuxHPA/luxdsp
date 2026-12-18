// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using LuxHPA.Api;

namespace LuxDsp.Server.Live;

/// <summary>
/// The live channel of the interface: <see cref="Snapshot"/> reads the state, and the server sends the new ones to
/// every connection as <c>Changed(snapshot, revision)</c>, in revision order; a connection still receiving a state gets
/// only the latest of those published meanwhile. <see cref="Follow"/> chooses the player of the control of the music
/// server the connection receives as <c>Player(snapshot, revision)</c>, and <see cref="Players"/> reads the players
/// every connection receives as <c>Players(list, revision)</c> (<see cref="PlayerFeed"/>). A connection needs a
/// session; it closes when the session ends and when the server stops
/// </summary>
[Authorize(AuthenticationSchemes = SessionAuthentication.SchemeName)]
public sealed class LiveHub : Hub
{
    #region Fields

    /// <summary>
    /// The state the hub publishes
    /// </summary>
    private readonly LiveFeed _feed;

    /// <summary>
    /// The player section of the hub
    /// </summary>
    private readonly PlayerFeed _players;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the hub of a connection
    /// </summary>
    /// <param name="feed">The state the hub publishes</param>
    /// <param name="players">The player section of the hub</param>
    public LiveHub(LiveFeed feed, PlayerFeed players)
    {
        this._feed = feed;
        this._players = players;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The state of the server now, with its revision
    /// </summary>
    /// <returns>The state with its revision</returns>
    public Task<LiveSnapshot> Snapshot() => this._feed.ReadAsync(this.Context.ConnectionId, this.Context.ConnectionAborted);

    /// <summary>
    /// Follows <paramref name="playerId"/>, or none, in place of the player the connection followed
    /// </summary>
    /// <param name="playerId">The id of the player of the control of the music server, or <see langword="null"/></param>
    /// <returns>The player now, with its revision</returns>
    public Task<PlayerLive> Follow(string? playerId) =>
        this._players.FollowAsync(this.Context.ConnectionId, playerId, this.Context.ConnectionAborted);

    /// <summary>
    /// The players of the control of the music server now, with their revision
    /// </summary>
    /// <returns>The players with their revision</returns>
    public Task<PlayerListLive> Players() => this._players.PlayersAsync(this.Context.ConnectionId, this.Context.ConnectionAborted);

    /// <inheritdoc/>
    public override Task OnConnectedAsync()
    {
        this._players.Add(this.Context.ConnectionId);
        this._feed.Add(this.Context, this.Context.User!.FindFirst(SessionAuthentication.TokenClaim)!.Value);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public override Task OnDisconnectedAsync(Exception? exception)
    {
        this._feed.Remove(this.Context.ConnectionId);
        this._players.Remove(this.Context.ConnectionId);
        return Task.CompletedTask;
    }

    #endregion
}
