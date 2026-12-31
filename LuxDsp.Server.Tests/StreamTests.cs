// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Media;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Profiles;
using LuxDsp.Engine.Sources;
using LuxHPA.Protocol.Messages;
using Microsoft.Extensions.Logging.Abstractions;
using System.IO.Pipelines;
using System.Threading.Channels;
using Stream = LuxDsp.Engine.Pipeline.Stream;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The events of a stream over a change of its chain
/// </summary>
public sealed class StreamTests
{
    #region Public methods

    /// <summary>
    /// A stream whose chain changes before the player holds enough audio tells that it does once it does in the epoch
    /// of the new chain
    /// </summary>
    [Fact]
    public async Task AStreamThatChangesChainWhileItFillsTellsWhenItIsFull()
    {
        const int window = 64 * 1024;
        FlowPlayer player = new FlowPlayer(8);
        RuntimeChain chain = RuntimeChain.Resolve(
            null,
            new PlayerConversion(true, new Mode.Automatic()),
            new Source.Dsd(FlowPlayer.BitRate),
            player.Handle.Capabilities(),
            new ChainBackend.Cpu(false));
        StreamPlan plan = new StreamPlan(chain, new Front.Dsd(FlowPlayer.BitRate), 0);
        Pipe audio = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        using CancellationTokenSource cancel = new CancellationTokenSource();
        DsdReader reader = DsdReader.OfRaw(new PushedSource(audio.Reader.AsStream(), cancel.Token));
        PreparedTrack track = new PreparedTrack(1, new TrackInput.Dsd(reader, FlowPlayer.BitRate), null);
        Channel<StreamEvent> events = Channel.CreateUnbounded<StreamEvent>();
        Stream stream = new Stream(
            new Invocation("sox", []),
            plan,
            track,
            player.Handle,
            new WireU64(1),
            false,
            events.Writer,
            NullLogger.Instance,
            () => false,
            cancel.Token);
        Task<StreamOutcome> run = stream.RunAsync();

        await player.PrepareAsync(window);
        (await NextAsync<StreamEvent.Prepared>(events)).Acknowledged.SetResult();
        stream.Handle.Swap(new WireU64(2), plan, false);
        (await NextAsync<StreamEvent.Swapping>(events)).Acknowledged.SetResult();
        await player.StopAsync();
        await player.PrepareAsync(window);
        (await NextAsync<StreamEvent.Prepared>(events)).Acknowledged.SetResult();
        await audio.Writer.WriteAsync(new byte[4 * window]);

        await NextAsync<StreamEvent.Buffered>(events);

        await cancel.CancelAsync();
        await ((Task)run).ConfigureAwait(
            ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        player.Audio.Close();
        player.Audio.Drain();
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The next event of the stream, within 5 s
    /// </summary>
    /// <typeparam name="TEvent">What it is</typeparam>
    /// <param name="events">The events of the stream</param>
    /// <returns>The event</returns>
    private static async Task<TEvent> NextAsync<TEvent>(Channel<StreamEvent> events)
        where TEvent : StreamEvent =>
        Assert.IsType<TEvent>(await events.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));

    #endregion
}
