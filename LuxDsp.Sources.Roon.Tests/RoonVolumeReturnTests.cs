// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.RoonBroker.Protocol;
using LuxHPA.RoonBroker.Tests;

namespace LuxDsp.Sources.Roon.Tests;

/// <summary>
/// The volumes a player takes on its device go back to Roon
/// </summary>
public sealed class RoonVolumeReturnTests
{
    #region Public methods

    /// <summary>
    /// A volume the endpoint already has is not sent; another one is, and its gain is waited for
    /// </summary>
    [Fact]
    public async Task OnlyAVolumeTheEndpointHasNotGoesToRoon()
    {
        await using ConnectedControl roon = await ConnectedControl.StartAsync();

        Assert.Null(roon.Link.Send(0));
        Assert.Equal(1, roon.Link.Send(1));

        Assert.Equal(Volume(1), await roon.CalledAsync("SetVolume", 1));
    }

    /// <summary>
    /// The volume 0 of a muted endpoint comes back for a volume sent to it
    /// </summary>
    [Fact]
    public async Task AMutedEndpointAnswersWithVolume0()
    {
        await using ConnectedControl roon = await ConnectedControl.StartAsync();
        await roon.Core.PublishAsync(TestCore.QueueFixture.Endpoint(2, true));

        Assert.Equal(0, roon.Link.Send(1));
    }

    /// <summary>
    /// A level that goes up and back down before Roon shows the higher one is told down too: Roon would otherwise end
    /// on the higher one
    /// </summary>
    [Fact]
    public async Task ALevelBackToTheOneOfTheEndpointFollowsTheOneSentBefore()
    {
        await using ConnectedControl roon = await ConnectedControl.StartAsync();
        await roon.Core.PublishAsync(TestCore.QueueFixture.Endpoint(1, false));

        Assert.Equal(2, roon.Link.Send(2));
        Assert.Equal(Volume(2), await roon.CalledAsync("SetVolume", 1));
        Assert.Equal(1, roon.Link.Send(1));
        Assert.Equal(Volume(1), await roon.CalledAsync("SetVolume", 2));

        // Roon shows both in turn; the last one is then a volume it has
        await roon.Core.PublishAsync(TestCore.QueueFixture.Endpoint(2, false));
        await roon.Core.PublishAsync(TestCore.QueueFixture.Endpoint(1, false));
        Assert.Null(roon.Link.Send(1));
    }

    /// <summary>
    /// A volume of the device while the Core has closed the connection waits for the next one, without a failure
    /// </summary>
    [Fact]
    public async Task ADroppedSessionTakesNoVolume()
    {
        await using ConnectedControl roon = await ConnectedControl.StartAsync();
        using ManualResetEventSlim release = new ManualResetEventSlim();
        TaskCompletionSource held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The control stays on the session it has while it tells the change
        roon.Control.PlayerChanged += _ =>
        {
            held.TrySetResult();
            release.Wait();
        };
        using IDisposable followed = roon.Control.Follow(ConnectedControl.PlayerId);
        await held.Task.WaitAsync(roon.Core.Token);
        try
        {
            roon.Core.Disconnect();
            while (true)
            {
                try
                {
                    _ = roon.Core.Session.FindAll<LuxHPA.RoonBroker.Api.Profile>();
                }
                catch (IOException)
                {
                    break;
                }
                await Task.Delay(1, roon.Core.Token);
            }

            Assert.Null(roon.Link.Send(1));
        }
        finally
        {
            release.Set();
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The arguments of a volume
    /// </summary>
    /// <param name="volume">The volume</param>
    /// <returns>The encoded arguments</returns>
    private static byte[] Volume(int volume) => new WireWriter().Int32(volume).ToArray();

    #endregion
}
