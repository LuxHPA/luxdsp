// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Services;

/// <summary>
/// The connection of the host to the server's live hub (<c>/hubs/live</c>), authenticated as the API requests. It
/// retries by itself while the server is out of reach; <see cref="LiveState"/> drives it
/// </summary>
public interface ILiveChannel
{
    /// <summary>
    /// Raised when the channel is open: after the start, after each reconnection and, on a host that suspends the
    /// interface, when the interface comes back to the foreground. The state must be read again with
    /// <see cref="GetSnapshotAsync"/>
    /// </summary>
    event Func<Task>? Opened;

    /// <summary>
    /// Raised when the open channel dropped; it is reconnecting
    /// </summary>
    event Func<Task>? Interrupted;

    /// <summary>
    /// Raised when the server refused the session: the channel stopped and does not retry
    /// </summary>
    event Func<Task>? Refused;

    /// <summary>
    /// Raised for each state the server publishes, with its revision
    /// </summary>
    event Func<ControlSnapshot, ulong, Task>? Changed;

    /// <summary>
    /// Opens the channel, retrying while the server is out of reach
    /// </summary>
    /// <param name="cancellationToken">Stops the attempts</param>
    /// <returns>A task that completes when the channel is open or the server refused the session</returns>
    Task StartAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Closes the channel
    /// </summary>
    /// <returns>A task that completes when the channel is closed</returns>
    Task StopAsync();

    /// <summary>
    /// The whole state with its revision (hub method <c>Snapshot</c>)
    /// </summary>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>The state</returns>
    Task<LiveSnapshot> GetSnapshotAsync(CancellationToken cancellationToken);
}
