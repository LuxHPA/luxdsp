// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LuxDsp.Sources.Tests;

/// <summary>
/// A search of the music servers of a network that is a socket of the test
/// </summary>
internal static class SearchCheck
{
    #region Public methods

    /// <summary>
    /// Checks the question of a search and answers it
    /// </summary>
    /// <param name="search">The search</param>
    /// <param name="question">The question it sends</param>
    /// <param name="answers">The answers</param>
    /// <returns>The servers found</returns>
    public static async Task<IReadOnlyList<FoundServer>> RunAsync(
        ServerSearch search, string question, params string[] answers)
    {
        using UdpClient network = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        Task<IReadOnlyList<FoundServer>> found = search.RunAsync(
            [(IPEndPoint)network.Client.LocalEndPoint!], CancellationToken.None);
        UdpReceiveResult asked = await network.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(question, Encoding.UTF8.GetString(asked.Buffer));
        foreach (string answer in answers)
            await network.SendAsync(Encoding.UTF8.GetBytes(answer), asked.RemoteEndPoint);
        return await found;
    }

    #endregion
}
