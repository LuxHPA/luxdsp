// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Control;
using LuxDsp.Sources;
using LuxDsp.Sources.Roon;
using LuxDsp.Transports.SlimProto;
using LuxHPA.RoonBroker;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The control of Roon while its source gives way to another
/// </summary>
public sealed class RoonPlayerControlTests
{
    #region Public methods

    /// <summary>
    /// The feeds and the players that still hold the control of the source before take and leave players on it after it
    /// is disposed: a failure there stops the server
    /// </summary>
    [Fact]
    public async Task ADisposedControlStillTakesAndLeavesPlayers()
    {
        RoonPlayerControl control = new RoonPlayerControl(
            "127.0.0.1",
            [1],
            SlimProtoTransport.Kind,
            player => new RoonSqueezeboxKey(player.Mac.ToArray()),
            _ => { },
            new NoRecords(),
            NullLogger.Instance);
        await control.DisposeAsync();

        control.Follow("player").Dispose();
        control.Attach(new PlayerIdentity("player", "Player", new MacAddress([2, 0, 0, 0, 0, 1]), false)).Dispose();
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// No device set up
    /// </summary>
    private sealed class NoRecords : IRoonDeviceRecords
    {
        /// <inheritdoc/>
        public Task<IReadOnlySet<string>> SetUpAsync(TransportKind transport, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());

        /// <inheritdoc/>
        public Task MarkSetUpAsync(string playerId, TransportKind transport, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    #endregion
}
