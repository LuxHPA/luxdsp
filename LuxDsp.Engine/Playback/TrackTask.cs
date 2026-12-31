// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Media;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Players;
using LuxDsp.Engine.Profiles;
using LuxDsp.Engine.SignalPath;
using LuxDsp.Engine.Sources;
using LuxDsp.Sources;
using LuxHPA.Protocol.Messages;
using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Channels;
using PipelineStream = LuxDsp.Engine.Pipeline.Stream;

namespace LuxDsp.Engine.Playback;

/// <summary>
/// The tasks that open the sources of the tracks and run their streams
/// </summary>
internal static class TrackTask
{
    #region Constants

    /// <summary>
    /// Capacity of the release channel of a track
    /// </summary>
    private const int Releases = 4;

    /// <summary>
    /// Capacity of the event channel of a stream
    /// </summary>
    private const int StreamEvents = 16;

    /// <summary>
    /// Capacity of the ICY metadata queue of a source
    /// </summary>
    private const int MetadataBlocks = 4;

    #endregion

    #region Static fields

    /// <summary>
    /// Writes the settings the processing hash covers as the hash reads them
    /// </summary>
    private static readonly JsonWriterOptions s_hashWriting = new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the task that opens the source of <paramref name="start"/>, or takes the one <paramref name="opened"/>
    /// holds, and runs its stream in <paramref name="epoch"/>, until <paramref name="parent"/>
    /// </summary>
    /// <param name="start">The request of the track</param>
    /// <param name="opened">What a group preparation opened for the track, if anything</param>
    /// <param name="actor">The actor of the player</param>
    /// <param name="epoch">The epoch the stream starts in, which identifies it</param>
    /// <param name="events">The events of the track tasks</param>
    /// <param name="parent">Stops the task</param>
    /// <returns>The track that owns the player</returns>
    /// <exception cref="InvalidOperationException">The player is no longer registered</exception>
    public static async Task<CurrentTrack> SpawnAsync(
        TrackRequest start,
        OpenedSource? opened,
        PlayerActor actor,
        WireU64 epoch,
        ChannelWriter<TrackEvent> events,
        CancellationToken parent)
    {
        PlaybackLog.TrackTaskStarted(actor.Logger, epoch.Value);
        ActivePlayer active = actor.Active;
        if (actor.Registry.TrackSetup(active.Id, active.Generation) is not TrackSetup setup)
        {
            if (opened is not null)
                await opened.ShutdownAsync();
            throw new InvalidOperationException("player is no longer registered");
        }

        Channel<uint> release = Channel.CreateBounded<uint>(Releases);
        CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(parent);
        CancellationToken token = cancel.Token;
        Task task = Task.Run(async () =>
        {
            TrackEvent outcome;
            try
            {
                outcome = new TrackEvent.ProductionComplete(epoch, await PlayAsync(start, opened, actor, setup, epoch, release.Reader, events, token));
            }
            catch (Exception error)
            {
                outcome = new TrackEvent.Failed(epoch, error.Message, ConversionRefusal.IssuesOf(error));
            }

            try
            {
                await events.WriteAsync(outcome, token);
            }
            catch (Exception error)
            {
                // The actor no longer follows the track
                if (error is not OperationCanceledException && error is not ChannelClosedException)
                    throw;
            }
        });
        return new CurrentTrack
        {
            Epoch = epoch,
            StreamId = epoch,
            Setup = setup,
            Release = release.Writer,
            Cancel = cancel,
            Task = task,
            Autoplay = start.Autoplay,
            StartsPrepared = start.Autoplay,
            Running = start.Autoplay,
            Requests = new Dictionary<ulong, TrackRequest> { [1] = start },
        };
    }

    /// <summary>
    /// The plan of the chain the player settings <paramref name="setup"/> give for <paramref name="source"/> read
    /// through <paramref name="front"/>, with the impulse leases it holds, which the caller releases
    /// </summary>
    /// <param name="actor">The actor of the player</param>
    /// <param name="setup">The player settings</param>
    /// <param name="source">The source the conversion sees</param>
    /// <param name="front">The front the chain reads</param>
    /// <param name="cancel">Stops the preparation of the chain</param>
    /// <returns>The plan with its impulse leases</returns>
    /// <exception cref="ConversionRefusal">The conversion cannot play the source</exception>
    /// <exception cref="InvalidOperationException">The profile cannot be loaded or prepared</exception>
    public static async Task<PlannedStream> PlanStreamAsync(
        PlayerActor actor,
        TrackSetup setup,
        Source source,
        Front front,
        CancellationToken cancel)
    {
        Capabilities capabilities = actor.Active.Handle.Capabilities();
        PlayerConversion conversion = setup.Conversion;
        ProfileAssignment? profile = conversion.BitPerfect ? null : setup.Profile;
        LoadedProfile? loaded = profile is null ? null : await actor.Profiles.LoadAsync(profile.Id);
        try
        {
            ulong processing = ProcessingHash(conversion, profile);
            RuntimeChain chain = RuntimeChain.Resolve(loaded, conversion, source, capabilities, actor.Engine.ChainBackend());
            PlaybackLog.ChainResolved(actor.Logger, chain.Identity, chain.ImpulseRefs.Count, chain.Dsp?.LatencySamples ?? 0);
            await chain.PrepareAsync(actor.Engine, actor.Library, actor.Analyzer, cancel);
            return new PlannedStream(new StreamPlan(chain, front, processing), loaded?.Resolver);
        }
        catch
        {
            loaded?.Resolver.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Starts the preparation of the next track of the stream, until <paramref name="parent"/>
    /// </summary>
    /// <param name="actor">The actor of the player</param>
    /// <param name="request">The track that may join the stream</param>
    /// <param name="metaint">The ICY metadata interval of the release of the source, if received</param>
    /// <param name="events">The events of the track tasks</param>
    /// <param name="parent">Stops the preparation</param>
    /// <returns>The preparation</returns>
    public static GroupPreparation LaunchGroupPrepare(
        PlayerActor actor,
        PendingGroupRequest request,
        uint? metaint,
        ChannelWriter<TrackEvent> events,
        CancellationToken parent)
    {
        CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(parent);
        CancellationToken token = cancel.Token;
        Task task = Task.Run(async () =>
        {
            try
            {
                await PrepareGroupNextAsync(actor, request, metaint, events, token);
            }
            catch (Exception error)
            {
                try
                {
                    await events.WriteAsync(new TrackEvent.Failed(request.Stream, error.Message, new List<Issue>()), token);
                }
                catch (Exception closed)
                {
                    // The actor no longer follows the preparation
                    if (closed is not OperationCanceledException && closed is not ChannelClosedException)
                        throw;
                }
            }
        });
        return new GroupPreparation(cancel, task);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Opens the source of the track, or takes the opened one, and runs its stream to the end
    /// </summary>
    /// <param name="start">The request of the track</param>
    /// <param name="opened">What a group preparation opened for the track, if anything</param>
    /// <param name="actor">The actor of the player</param>
    /// <param name="setup">The player settings the stream plays with</param>
    /// <param name="epoch">The epoch the stream starts in, which identifies it</param>
    /// <param name="released">The release of the source, with its ICY metadata interval</param>
    /// <param name="events">The events of the track tasks</param>
    /// <param name="cancel">Stops the track</param>
    /// <returns>How the stream ended</returns>
    private static async Task<StreamOutcome> PlayAsync(
        TrackRequest start,
        OpenedSource? opened,
        PlayerActor actor,
        TrackSetup setup,
        WireU64 epoch,
        ChannelReader<uint> released,
        ChannelWriter<TrackEvent> events,
        CancellationToken cancel)
    {
        ActivePlayer active = actor.Active;
        PlaybackEngines engine = actor.Engine;
        OpenedInput input;
        if (opened is not null)
        {
            input = await TakeOpenedAsync(opened, engine, epoch, events, cancel);
        }
        else
        {
            input = await OpenSourceAsync(start, actor, epoch, released, events, cancel);
        }

        PreparedTrack track = input.Track;
        PlannedStream planned;
        Invocation sox;
        try
        {
            planned = await PlanStreamAsync(actor, setup, input.Source, track.Front(), cancel);
            try
            {
                sox = engine.Chain();
            }
            catch
            {
                planned.Leases?.Dispose();
                throw;
            }
        }
        catch
        {
            await track.ShutdownAsync();
            throw;
        }

        PipelineSlot? slot = actor.Slots.TryAcquire();
        if (slot is null)
        {
            try
            {
                slot = await WaitForSlotAsync(actor, cancel);
            }
            catch
            {
                planned.Leases?.Dispose();
                await track.ShutdownAsync();
                throw;
            }
        }

        using PipelineSlot held = slot;
        StreamPlan plan = planned.Plan;
        StreamLeases leases = new StreamLeases(planned.Leases);
        try
        {
            Channel<StreamEvent> streamEvents = Channel.CreateBounded<StreamEvent>(StreamEvents);
            using CancellationTokenSource streamCancel = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            PipelineStream stream = new PipelineStream(
                sox, plan, track, active.Handle, epoch, streamEvents.Writer, actor.Logger, () => actor.Registry.Waveforms, streamCancel.Token);
            StreamState state = new StreamState
            {
                Handle = stream.Handle,
                Compatibility = Compatibility.Of(setup.Profile, plan),
                Signal = Signal.Of(SignalPaths.SourceSteps(input.Label, input.Source, input.Reading), plan, engine.Settings.Backend, setup.Conversion.BitPerfect),
                Source = input.Source,
                Leases = leases,
            };
            try
            {
                await events.WriteAsync(new TrackEvent.StreamReady(epoch, state), cancel);
            }
            catch
            {
                stream.Handle.Close();
                await track.ShutdownAsync();
                throw;
            }

            Task<StreamOutcome> run = stream.RunAsync();
            try
            {
                await ForwardStreamEventsAsync(streamEvents, run, leases, events, epoch, cancel);
            }
            catch
            {
                // The stream stops; what it sent and nobody takes is let go
                await streamCancel.CancelAsync();
                DiscardStreamEvents(streamEvents.Reader);
                await ((Task)run).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                streamEvents.Writer.TryComplete();
                DiscardStreamEvents(streamEvents.Reader);
                throw;
            }
            return await run;
        }
        finally
        {
            leases.End();
        }
    }

    /// <summary>
    /// Takes the source a group preparation opened for the track, as the first track of a stream in
    /// <paramref name="epoch"/>; a source that failed to open fails the track with its error
    /// </summary>
    /// <param name="opened">What the group preparation opened</param>
    /// <param name="engine">The engines the player plays with</param>
    /// <param name="epoch">The epoch the stream starts in, which identifies it</param>
    /// <param name="events">The events of the track tasks</param>
    /// <param name="cancel">Stops the track</param>
    /// <returns>The source ready to feed</returns>
    private static async Task<OpenedInput> TakeOpenedAsync(
        OpenedSource opened,
        PlaybackEngines engine,
        WireU64 epoch,
        ChannelWriter<TrackEvent> events,
        CancellationToken cancel)
    {
        try
        {
            engine.Sox.EnsureReady();
            if (opened.Connection is SourceConnection connection)
                await events.WriteAsync(new TrackEvent.Connected(epoch, 1, connection.Response, connection.Counter), cancel);
        }
        catch
        {
            if (opened.Input is OpenedInput unused)
                await unused.Track.ShutdownAsync();
            throw;
        }

        // An opened source without input carries the error that fails the track
        OpenedInput input = opened.Input ?? throw opened.Error!;
        input.MetadataStream.Publish(epoch);
        return input with { Track = new PreparedTrack(1, input.Track.Input, input.Track.MetadataTask) };
    }

    /// <summary>
    /// Opens the source of the track, waits for its release when the source asks for it, and opens its input
    /// </summary>
    /// <param name="start">The request of the track</param>
    /// <param name="actor">The actor of the player</param>
    /// <param name="epoch">The epoch the stream starts in, which identifies it</param>
    /// <param name="released">The release of the source, with its ICY metadata interval</param>
    /// <param name="events">The events of the track tasks</param>
    /// <param name="cancel">Stops the track</param>
    /// <returns>The source ready to feed</returns>
    /// <exception cref="InvalidOperationException">The source cannot play, or the track ended before its release</exception>
    private static async Task<OpenedInput> OpenSourceAsync(
        TrackRequest start,
        PlayerActor actor,
        WireU64 epoch,
        ChannelReader<uint> released,
        ChannelWriter<TrackEvent> events,
        CancellationToken cancel)
    {
        actor.Engine.Sox.EnsureReady();
        (TrackSource source, ResponseHead? response) = await OpenOriginAsync(start.Origin, cancel);
        try
        {
            PlaybackLog.SourceConnected(actor.Logger, response?.ContentType ?? "none");
            await events.WriteAsync(new TrackEvent.Connected(epoch, 1, response?.Raw, source.Transport), cancel);
        }
        catch
        {
            source.Dispose();
            throw;
        }

        return await OpenTrackAsync(
            source, response, start, 1, () => TakeReleaseAsync(released, cancel), actor, epoch, events, cancel);
    }

    /// <summary>
    /// The release of the source of a track, once the music server gives it
    /// </summary>
    /// <param name="released">The releases of the track</param>
    /// <param name="cancel">Stops the track</param>
    /// <returns>The ICY metadata interval of the release</returns>
    /// <exception cref="InvalidOperationException">The track ended before its release</exception>
    private static async Task<uint> TakeReleaseAsync(ChannelReader<uint> released, CancellationToken cancel)
    {
        try
        {
            return await released.ReadAsync(cancel);
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("track cancelled");
        }
        catch (ChannelClosedException)
        {
            throw new InvalidOperationException("track release closed");
        }
    }

    /// <summary>
    /// Opens the input of a track on its connected source, once released when the source asks for it, with the task
    /// that sends its metadata. The track owns <paramref name="source"/>.
    /// </summary>
    /// <param name="source">The source</param>
    /// <param name="response">The response head of an HTTP source</param>
    /// <param name="start">The request of the track</param>
    /// <param name="trackId">The id of the track in its stream</param>
    /// <param name="release">Gives the ICY metadata interval of the release of the source</param>
    /// <param name="actor">The actor of the player</param>
    /// <param name="stream">The stream the metadata belongs to</param>
    /// <param name="events">The events of the track tasks</param>
    /// <param name="cancel">Stops the track</param>
    /// <returns>The source ready to feed</returns>
    /// <exception cref="InvalidOperationException">The source cannot play</exception>
    private static async Task<OpenedInput> OpenTrackAsync(
        TrackSource source,
        ResponseHead? response,
        TrackRequest start,
        ulong trackId,
        Func<Task<uint>> release,
        PlayerActor actor,
        WireU64 stream,
        ChannelWriter<TrackEvent> events,
        CancellationToken cancel)
    {
        Watch<WireU64> metadataStream = new Watch<WireU64>(stream);
        JoinHandle metadataTask = SpawnMetadata(source, events, metadataStream, cancel);
        SourceInput input;
        try
        {
            if (response is { Status: < 200 or >= 300 })
                throw new InvalidOperationException($"HTTP source returned status {response.Status}");

            if (start.AwaitsRelease)
            {
                uint metaint = await release();
                (source as HttpSource)?.ConfigureIcyMetadata(metaint);
            }

            if (start.Format is SourceFormat.Unsupported unsupported)
                throw new InvalidOperationException(unsupported.Reason);

            if (start.Format == SourceFormat.Pending)
                throw new InvalidOperationException("source format was never declared");

            input = await OpenInputAsync(actor.Engine, source, start.Format, actor.Logger, cancel);
        }
        catch
        {
            // The closed source ends the metadata task
            source.Dispose();
            await PreparedTrack.JoinMetadataTaskAsync(metadataTask);
            throw;
        }

        PreparedTrack track = new PreparedTrack(trackId, input.Input, metadataTask);
        return new OpenedInput(track, input.Source, input.Label, input.Reading, metadataStream);
    }

    /// <summary>
    /// Waits for a free pipeline slot, showing the player as waiting for capacity meanwhile
    /// </summary>
    /// <param name="actor">The actor of the player</param>
    /// <param name="cancel">Stops the wait</param>
    /// <returns>The slot</returns>
    private static async Task<PipelineSlot> WaitForSlotAsync(PlayerActor actor, CancellationToken cancel)
    {
        ActivePlayer active = actor.Active;
        actor.Registry.SetCapacityWait(active.Id, active.Generation, true);
        try
        {
            return await actor.Slots.AcquireAsync(cancel);
        }
        finally
        {
            // The wait ends before the shutdown of a failed track, which may take its whole budget
            actor.Registry.SetCapacityWait(active.Id, active.Generation, false);
        }
    }

    /// <summary>
    /// Forwards the events of the stream to the actor, tagged with <paramref name="epoch"/>, until the stream has ended
    /// and its events are out; the plans the events let go release their leases
    /// </summary>
    /// <param name="streamEvents">The events of the stream</param>
    /// <param name="run">The run of the stream</param>
    /// <param name="leases">The impulse leases of the plans of the stream</param>
    /// <param name="events">The events of the track tasks</param>
    /// <param name="epoch">The epoch that identifies the stream</param>
    /// <param name="cancel">Stops the track</param>
    /// <returns>A task that completes once every event of the stream is forwarded</returns>
    private static async Task ForwardStreamEventsAsync(
        Channel<StreamEvent> streamEvents,
        Task<StreamOutcome> run,
        StreamLeases leases,
        ChannelWriter<TrackEvent> events,
        WireU64 epoch,
        CancellationToken cancel)
    {
        Task<bool>? waiting = null;
        while (true)
        {
            waiting ??= streamEvents.Reader.WaitToReadAsync().AsTask();
            if (!waiting.IsCompleted && !run.IsCompleted)
                await Task.WhenAny(waiting, run);
            // The events the stream sent before it ended still go out
            if (run.IsCompleted)
                streamEvents.Writer.TryComplete();
            if (!await waiting)
                return;

            waiting = null;
            while (streamEvents.Reader.TryRead(out StreamEvent? streamEvent))
            {
                TrackEvent forwarded;
                // The plan of a refused swap is gone; a prepared swap lets the plan before it go
                switch (streamEvent)
                {
                    case StreamEvent.SourceComplete complete:
                        forwarded = new TrackEvent.GroupSourceComplete(epoch, complete.TrackId, complete.SourceBytes);
                        break;
                    case StreamEvent.Promoted promoted:
                        forwarded = new TrackEvent.GroupPromoted(epoch, promoted.TrackId);
                        break;
                    case StreamEvent.Swapping swapping:
                        forwarded = new TrackEvent.Swapping(epoch, swapping.Epoch, swapping.Acknowledged);
                        break;
                    case StreamEvent.SwapRefused refused:
                        forwarded = new TrackEvent.SwapRefused(epoch, refused.Epoch);
                        leases.Drop(refused.Epoch);
                        break;
                    case StreamEvent.Prepared prepared:
                        forwarded = new TrackEvent.Prepared(epoch, prepared.Epoch, prepared.Format, prepared.Command, prepared.Acknowledged);
                        leases.Promote(prepared.Epoch);
                        break;
                    default:
                        forwarded = new TrackEvent.Buffered(epoch);
                        break;
                }

                try
                {
                    await events.WriteAsync(forwarded, cancel);
                }
                catch
                {
                    await forwarded.DiscardAsync();
                    throw;
                }
            }
        }
    }

    /// <summary>
    /// Refuses the acknowledgements of the stream events nobody forwards
    /// </summary>
    /// <param name="reader">The events of the stream</param>
    private static void DiscardStreamEvents(ChannelReader<StreamEvent> reader)
    {
        while (reader.TryRead(out StreamEvent? streamEvent))
        {
            switch (streamEvent)
            {
                case StreamEvent.Prepared prepared:
                    prepared.Acknowledged.TrySetCanceled();
                    break;
                case StreamEvent.Swapping swapping:
                    swapping.Acknowledged.TrySetCanceled();
                    break;
            }
        }
    }

    /// <summary>
    /// Opens the source <paramref name="origin"/> names; <paramref name="cancel"/> stops every later read as well
    /// </summary>
    /// <param name="origin">Where the bytes of the track come from</param>
    /// <param name="cancel">Stops the open and every later read</param>
    /// <returns>The source, with the response head of an HTTP one</returns>
    private static async Task<OpenedTrackSource> OpenOriginAsync(TrackOrigin origin, CancellationToken cancel) => origin switch
    {
        HttpOrigin http => await HttpSource.OpenAsync(http.Endpoint, http.Request, cancel),
        PushedOrigin pushed => new OpenedTrackSource(new PushedSource(pushed.Audio, cancel), null),
        FileOrigin file => new OpenedTrackSource(await FileSource.OpenAsync(file, cancel), null),
        _ => throw new UnreachableException(),
    };

    /// <summary>
    /// Sends the ICY metadata of <paramref name="source"/> to the actor, tagged with the stream
    /// <paramref name="stream"/> holds, until the source closes or <paramref name="cancel"/>
    /// </summary>
    /// <param name="source">The source; only an HTTP one carries metadata</param>
    /// <param name="events">The events of the track tasks</param>
    /// <param name="stream">The stream the metadata belongs to</param>
    /// <param name="cancel">Stops the task</param>
    /// <returns>The metadata task</returns>
    private static JoinHandle SpawnMetadata(TrackSource source, ChannelWriter<TrackEvent> events, Watch<WireU64> stream, CancellationToken cancel)
    {
        Channel<byte[]> metadata = Channel.CreateBounded<byte[]>(MetadataBlocks);
        if (source is HttpSource http)
            http.SetMetadataSender(metadata.Writer);
        else
            metadata.Writer.Complete();

        return JoinHandle.Spawn(
            async token =>
            {
                try
                {
                    await foreach (byte[] bytes in metadata.Reader.ReadAllAsync(token))
                        await events.WriteAsync(new TrackEvent.Metadata(stream.Current.Value, bytes), token);
                }
                catch (Exception error)
                {
                    // The track or the actor has gone
                    if (error is not OperationCanceledException && error is not ChannelClosedException)
                        throw;
                }
            },
            cancel);
    }

    /// <summary>
    /// The input of a source, with the source the conversion sees. The input owns <paramref name="source"/>.
    /// </summary>
    /// <param name="engine">The engines the player plays with</param>
    /// <param name="source">The source</param>
    /// <param name="format">The format the music server declares</param>
    /// <param name="logger">The log of the player</param>
    /// <param name="cancel">Stops the opening of the decoder</param>
    /// <returns>The input with what the signal path shows of it</returns>
    /// <exception cref="InvalidOperationException">The source cannot play</exception>
    /// <exception cref="ConversionRefusal">The source rate is below the server minimum</exception>
    private static async Task<SourceInput> OpenInputAsync(
        PlaybackEngines engine,
        TrackSource source,
        SourceFormat format,
        ILogger logger,
        CancellationToken cancel)
    {
        try
        {
            // The layout a pushed source declares holds for its bytes, which play without a look at their content
            if (format is SourceFormat.RawDsd raw)
                return BitstreamInput(DsdReader.OfRaw(source), raw.BitRateHz, format.Label);

            SourceFormat.Pcm? pcm = format as SourceFormat.Pcm;
            Container? container = source is PushedSource ? null : await ContainerDetection.DetectAsync(source, pcm is not null);
            if (container is null && pcm is not null)
                return await OpenRawAsync(engine, source, pcm.Layout, logger, cancel);

            Container detected = container ?? throw new InvalidOperationException("source content is not a recognized audio format");
            string label = detected.Label();
            FileSource? file = source is FileSource opened && opened.Start > TimeSpan.Zero ? opened : null;
            if (detected.IsDsd())
            {
                (DsdReader reader, AudioFormat dsdFormat) = await DsdReader.OpenAsync(source, file?.Start ?? TimeSpan.Zero);
                if (dsdFormat is not AudioFormat.Dsd dsd)
                {
                    reader.Dispose();
                    throw new InvalidOperationException("DSD reader returned PCM");
                }
                return BitstreamInput(reader, dsd.BitRateHz, label);
            }

            if (!engine.Sox.Formats.Contains(detected.SoxType()) || !detected.SoxCodecs().All(engine.Sox.Codecs.Contains))
                throw new InvalidOperationException($"SoX cannot decode {label} sources");

            TimeSpan discard = file is null ? TimeSpan.Zero : await TrackStart.SeekAsync(file, detected);

            // FLAC declares its sample size; the other decoded containers leave it unknown
            ushort? bits = detected == Container.Flac ? await ContainerDetection.FlacBitsAsync(source) : null;
            Decoder decoder = await Decoder.OpenAsync(engine.Decoder(), source, new DecoderInput.Encoded(detected.SoxType(), discard), logger, cancel);
            uint rate = decoder.Rate;
            if (rate < Conversions.MinSourceRateHz)
            {
                try
                {
                    await decoder.FinishAsync(true);
                }
                catch (InvalidOperationException)
                {
                    // The track is refused: how its decoder ended does not matter
                }
                throw ConversionRefusal.One(new Issue(IssueCode.SourceRateBelowMinimum).Rate(rate));
            }

            return new SourceInput(new TrackInput.Pcm(decoder), new Source.Pcm(rate, bits), label, new Reading.Decoder(decoder.Args, decoder.Command));
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The input of a DSD bitstream
    /// </summary>
    /// <param name="reader">The reader of the bitstream</param>
    /// <param name="bitRateHz">The DSD bit rate</param>
    /// <param name="label">The name of the source format</param>
    /// <returns>The input with what the signal path shows of it</returns>
    private static SourceInput BitstreamInput(DsdReader reader, uint bitRateHz, string label) =>
        new SourceInput(new TrackInput.Dsd(reader, bitRateHz), new Source.Dsd(bitRateHz), label, new Reading.Bitstream());

    /// <summary>
    /// The input of raw PCM samples
    /// </summary>
    /// <param name="engine">The engines the player plays with</param>
    /// <param name="source">The source of the samples</param>
    /// <param name="layout">The layout the music server declares</param>
    /// <param name="logger">The log of the player</param>
    /// <param name="cancel">Stops the decoder</param>
    /// <returns>The input with what the signal path shows of it</returns>
    /// <exception cref="InvalidOperationException">SoX could not start</exception>
    /// <exception cref="ConversionRefusal">The source rate is below the server minimum</exception>
    private static async Task<SourceInput> OpenRawAsync(
        PlaybackEngines engine,
        TrackSource source,
        PcmLayout layout,
        ILogger logger,
        CancellationToken cancel)
    {
        if (layout.Rate < Conversions.MinSourceRateHz)
            throw ConversionRefusal.One(new Issue(IssueCode.SourceRateBelowMinimum).Rate(layout.Rate));

        Decoder raw = await Decoder.OpenAsync(engine.Decoder(), source, new DecoderInput.Raw(layout), logger, cancel);
        return new SourceInput(new TrackInput.Pcm(raw), new Source.Pcm(layout.Rate, layout.Bits), "pcm", new Reading.Decoder(raw.Args, raw.Command));
    }

    /// <summary>
    /// The processing hash of a chain: the first eight bytes of the SHA-256 of the conversion, its properties in
    /// ordinal order, and of the profile with its revision
    /// </summary>
    /// <param name="conversion">The conversion of the player</param>
    /// <param name="profile">The profile the chain applies, if any</param>
    /// <returns>The processing hash</returns>
    private static ulong ProcessingHash(PlayerConversion conversion, ProfileAssignment? profile)
    {
        ArrayBufferWriter<byte> settings = new ArrayBufferWriter<byte>();
        using (Utf8JsonWriter writer = new Utf8JsonWriter(settings, s_hashWriting))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("conversion");
            using (JsonDocument document = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(conversion, EngineJsonContext.Relaxed.PlayerConversion)))
            {
                WriteSorted(writer, document.RootElement);
            }
            writer.WritePropertyName("profile");
            if (profile is null)
            {
                writer.WriteNullValue();
            }
            else
            {
                writer.WriteStartArray();
                writer.WriteStringValue(profile.Id);
                writer.WriteNumberValue(profile.Revision);
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }
        return BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(settings.WrittenSpan));
    }

    /// <summary>
    /// Writes <paramref name="element"/> with the properties of every object in ordinal order of their names, as the
    /// processing hash reads them
    /// </summary>
    /// <param name="writer">The writer</param>
    /// <param name="element">The element to write</param>
    private static void WriteSorted(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (JsonProperty property in element.EnumerateObject().OrderBy(entry => entry.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteSorted(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement child in element.EnumerateArray())
                    WriteSorted(writer, child);
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    /// <summary>
    /// Prepares the next track of a stream; a track the stream cannot take, or that fails, breaks the group and starts
    /// its own stream with what was opened here
    /// </summary>
    /// <param name="actor">The actor of the player</param>
    /// <param name="request">The track that may join the stream</param>
    /// <param name="metaint">The ICY metadata interval of the release of the source, if received</param>
    /// <param name="events">The events of the track tasks</param>
    /// <param name="cancel">Stops the preparation</param>
    /// <returns>A task that completes once the track is handed to the actor</returns>
    /// <exception cref="InvalidOperationException">The actor did not take the track</exception>
    private static async Task PrepareGroupNextAsync(
        PlayerActor actor,
        PendingGroupRequest request,
        uint? metaint,
        ChannelWriter<TrackEvent> events,
        CancellationToken cancel)
    {
        TrackRequest start = request.Start;
        WireU64 stream = request.Stream;
        // An error of the next track fails it when it starts: the current one plays to the end
        TrackSource source;
        ResponseHead? response;
        try
        {
            if (!start.Format.IsPlayable)
                throw new InvalidOperationException("group next track requires a declared format");

            (source, response) = await OpenOriginAsync(start.Origin, cancel);
        }
        catch (Exception error)
        {
            await PublishGroupBreakAsync(events, request, new OpenedSource(null, null, error), cancel);
            return;
        }

        SourceConnection connection = new SourceConnection(response?.Raw, source.Transport);
        OpenedInput input;
        try
        {
            input = await OpenTrackAsync(
                source,
                response,
                start,
                request.TrackId,
                () => Task.FromResult(
                    metaint ?? throw new InvalidOperationException("deferred group source was never released")),
                actor,
                stream,
                events,
                cancel);
        }
        catch (Exception error)
        {
            await PublishGroupBreakAsync(events, request, new OpenedSource(connection, null, error), cancel);
            return;
        }

        PreparedTrack track = input.Track;
        ActivePlayer active = actor.Active;
        if (actor.Registry.TrackSetup(active.Id, active.Generation) is not TrackSetup setup)
        {
            await track.ShutdownAsync();
            throw new InvalidOperationException("player is no longer registered");
        }

        PlannedStream planned;
        try
        {
            planned = await PlanStreamAsync(actor, setup, input.Source, track.Front(), cancel);
        }
        catch (Exception error)
        {
            await track.ShutdownAsync();
            await PublishGroupBreakAsync(events, request, new OpenedSource(connection, null, error), cancel);
            return;
        }

        // The plan only tells whether the track can join: its leases go with it
        using ImpulseResolver? leases = planned.Leases;
        Compatibility compatibility = Compatibility.Of(setup.Profile, planned.Plan);
        if (compatibility != request.Expected)
        {
            await PublishGroupBreakAsync(events, request, new OpenedSource(connection, input, null), cancel);
            return;
        }

        try
        {
            await events.WriteAsync(new TrackEvent.Connected(stream, request.TrackId, connection.Response, connection.Counter), cancel);
        }
        catch (ChannelClosedException)
        {
            await track.ShutdownAsync();
            throw new InvalidOperationException("track event receiver closed before source response");
        }
        catch (OperationCanceledException)
        {
            await track.ShutdownAsync();
            throw;
        }

        try
        {
            TrackEvent.NextGroupPrepared prepared = new TrackEvent.NextGroupPrepared(
                stream,
                compatibility,
                track,
                SignalPaths.SourceSteps(input.Label, input.Source, input.Reading),
                start.Autoplay);
            await events.WriteAsync(prepared, cancel);
        }
        catch (OperationCanceledException)
        {
            await track.ShutdownAsync();
            throw new InvalidOperationException("next group preparation cancelled before publication");
        }
        catch (ChannelClosedException)
        {
            await track.ShutdownAsync();
            throw new InvalidOperationException("track event receiver closed before publication");
        }
    }

    /// <summary>
    /// Hands the actor a track that starts its own stream, with what was opened for it
    /// </summary>
    /// <param name="events">The events of the track tasks</param>
    /// <param name="request">The track that could not join the stream</param>
    /// <param name="opened">What was opened for the track</param>
    /// <param name="cancel">Stops the preparation</param>
    /// <returns>A task that completes once the actor has the track</returns>
    /// <exception cref="InvalidOperationException">The actor did not take it</exception>
    private static async Task PublishGroupBreakAsync(
        ChannelWriter<TrackEvent> events,
        PendingGroupRequest request,
        OpenedSource opened,
        CancellationToken cancel)
    {
        try
        {
            await events.WriteAsync(
                new TrackEvent.GroupBreak(request.Stream, request.TrackId, request.Start, opened), cancel);
        }
        catch (OperationCanceledException)
        {
            await opened.ShutdownAsync();
            throw new InvalidOperationException("group break publication cancelled");
        }
        catch (ChannelClosedException)
        {
            await opened.ShutdownAsync();
            throw new InvalidOperationException("track event receiver closed");
        }
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// The input of a source, with what the signal path shows of it
    /// </summary>
    /// <param name="Input">The input</param>
    /// <param name="Source">The source the conversion sees</param>
    /// <param name="Label">The container, for the signal path</param>
    /// <param name="Reading">How the server reads the source</param>
    private sealed record SourceInput(TrackInput Input, Source Source, string Label, Reading Reading);

    #endregion
}
