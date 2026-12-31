// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using Microsoft.Extensions.Logging.Abstractions;

namespace LuxDsp.Sources.Lms.Tests;

/// <summary>
/// The end of the connection of a control to its music server
/// </summary>
public sealed class ServerConnectionTests
{
    #region Public methods

    /// <summary>
    /// A session that fails while the control stops ends the connection like the stop itself
    /// </summary>
    [Fact]
    public async Task AFailureDuringTheStopEndsTheConnection()
    {
        using CancellationTokenSource stop = new CancellationTokenSource();
        List<ControlState> states = new List<ControlState>();
        ServerConnection connection = new ServerConnection("Server", NullLogger.Instance, states.Add);

        await connection.RunAsync(
            _ =>
            {
                stop.Cancel();
                throw new IOException("closed");
            },
            stop.Token);

        Assert.Empty(states);
    }

    #endregion
}
