// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Media;
using LuxDsp.Engine.Players;
using LuxDsp.Engine.Profiles;
using LuxDsp.Engine.SignalPath;
using LuxHPA.Protocol.Messages;
using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Threading.Channels;

namespace LuxDsp.Engine.Pipeline;

/// <summary>
/// How the front becomes the output
/// </summary>
internal abstract record Stage
{
    #region Constructor

    /// <summary>
    /// Only the nested stages derive from it
    /// </summary>
    private Stage()
    {
    }

    #endregion

    #region Properties

    /// <summary>
    /// The DSD bitstream as it is
    /// </summary>
    public static Stage NativeDsd { get; } = new NativeDsdStage();

    #endregion

    #region Nested classes

    /// <summary>
    /// A SoX process per epoch with these arguments: the front, the output and the effects of working rate, profile
    /// and final quantization. Without effects SoX writes the front at the output depth, and an integer source no
    /// wider than the output keeps its samples.
    /// </summary>
    /// <param name="Args">The arguments, after the global options</param>
    public sealed record Chain(IReadOnlyList<string> Args) : Stage
    {
        #region Public methods

        /// <summary>
        /// Two chains are equal when they run the same arguments
        /// </summary>
        /// <param name="other">The chain to compare with</param>
        /// <returns>Whether <paramref name="other"/> runs the same arguments</returns>
        public bool Equals(Chain? other) => other is not null && this.Args.SequenceEqual(other.Args);

        /// <inheritdoc/>
        public override int GetHashCode()
        {
            HashCode hash = new HashCode();
            foreach (string arg in this.Args)
                hash.Add(arg);
            return hash.ToHashCode();
        }

        #endregion
    }

    /// <summary>
    /// The stage behind <see cref="NativeDsd"/>
    /// </summary>
    private sealed record NativeDsdStage : Stage;

    #endregion
}

/// <summary>
/// The common FIR delay of a chain as the profile declares it
/// </summary>
/// <param name="Samples">The delay, in samples at the working rate</param>
/// <param name="RateHz">The working rate</param>
internal readonly record struct ChainLatency(ulong Samples, uint RateHz);

/// <summary>
/// What a stream runs for one chain
/// </summary>
internal sealed class StreamPlan
{
    #region Constructor

    /// <summary>
    /// The plan of <paramref name="chain"/> for <paramref name="front"/>, resolved from the settings that
    /// <paramref name="processing"/> identifies
    /// </summary>
    /// <param name="chain">The compiled chain</param>
    /// <param name="front">The front the chain reads</param>
    /// <param name="processing">Identifies the conversion and the profile the chain comes from</param>
    public StreamPlan(RuntimeChain chain, Front front, ulong processing)
    {
        this.Steps = SignalPaths.ChainSteps(chain, front);
        uint outputRate = PipelineFormat.OutputRate(chain.Output);
        this.Stage = this.Steps.Count > 0 && this.Steps[this.Steps.Count - 1].Kind == StepKind.Write
            ? new Stage.Chain(this.Steps[this.Steps.Count - 1].Args)
            : Stage.NativeDsd;
        if (chain.Dsp is CompiledChain dsp)
        {
            this.Latency = Scale(dsp.LatencySamples, outputRate, dsp.RateHz);
            this.Settling = Scale(dsp.SettlingSamples(), front.Rate, dsp.RateHz);
            this.DeclaredLatency = dsp.LatencySamples > 0 ? new ChainLatency(dsp.LatencySamples, dsp.RateHz) : null;
        }
        this.Front = front;
        this.Output = chain.Output;
        this.Identity = chain.Identity;
        this.Processing = processing;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The command line of the chain for an epoch that drops <paramref name="discard"/> output units first. An Opus
    /// epoch drops them before the encoder, as the last effect at the 48 kHz of the output; the other formats drop
    /// them from the output.
    /// </summary>
    /// <param name="sox">The SoX of the chains</param>
    /// <param name="discard">The output units the epoch drops first</param>
    /// <returns>The command line; <see langword="null"/> for native DSD, which runs no process</returns>
    public List<string>? Command(Invocation sox, ulong discard)
    {
        if (this.Stage is not Stage.Chain chain)
            return null;
        return sox.Command(this.Output is AudioFormat.Opus && discard > 0
            ? [.. chain.Args, "trim", $"{discard.ToString(CultureInfo.InvariantCulture)}s"]
            : chain.Args);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// <paramref name="samples"/> at <paramref name="workingRate"/> as units at <paramref name="rate"/>, rounded to the
    /// nearest and saturated
    /// </summary>
    /// <param name="samples">Samples at the working rate</param>
    /// <param name="rate">The rate of the units</param>
    /// <param name="workingRate">The working rate</param>
    /// <returns>The units</returns>
    private static ulong Scale(ulong samples, uint rate, uint workingRate)
    {
        UInt128 scaled = ((UInt128)samples * rate + workingRate / 2) / workingRate;
        return scaled > ulong.MaxValue ? ulong.MaxValue : (ulong)scaled;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The front the chain reads
    /// </summary>
    public Front Front { get; }

    /// <summary>
    /// The format the player receives
    /// </summary>
    public AudioFormat Output { get; }

    /// <summary>
    /// How the front becomes the output
    /// </summary>
    public Stage Stage { get; }

    /// <summary>
    /// The stages the chain runs; the last one holds the arguments of <see cref="Stage"/>
    /// </summary>
    public List<SignalStep> Steps { get; }

    /// <summary>
    /// Output units the chain delays every channel by
    /// </summary>
    public ulong Latency { get; }

    /// <summary>
    /// The common FIR delay as the profile declares it: samples at the working rate
    /// </summary>
    public ChainLatency? DeclaredLatency { get; }

    /// <summary>
    /// Front units a chain started afresh needs before its output is steady
    /// </summary>
    public ulong Settling { get; }

    /// <summary>
    /// Identifies the chain, to tell whether a new one differs
    /// </summary>
    public string Identity { get; }

    /// <summary>
    /// Identifies the conversion and the profile the chain comes from, for the player's <c>Prepare</c>
    /// </summary>
    public ulong Processing { get; }

    /// <summary>
    /// Units per second of the output
    /// </summary>
    public uint OutputRate => PipelineFormat.OutputRate(this.Output);

    /// <summary>
    /// Output units at the start of every epoch that the player's decoder drops: the pre-skip of Opus, 0 for the
    /// other formats
    /// </summary>
    public uint CodecDelay => PipelineFormat.CodecDelay(this.Output) ?? 0;

    #endregion
}

/// <summary>
/// Where an epoch ended; see <see cref="StreamOutcome"/>
/// </summary>
/// <param name="NextSequence">The sequence after the last block sent</param>
/// <param name="EndPosition">The output position after the last block sent</param>
/// <param name="OutputBytes">The bytes sent</param>
internal readonly record struct EpochOutcome(WireU64 NextSequence, WireU64 EndPosition, ulong OutputBytes);

/// <summary>
/// One epoch of a stream: the SoX chain that turns the front into the output format, one process that reads the
/// tracks one after the other, and the delivery of the output to the player, from a front unit to the end of the
/// stream or until the epoch is replaced
/// </summary>
/// <remarks>
/// The output of the chain is copied once, from the pipe of SoX (or from the front, for native DSD) into a buffer
/// rented from <see cref="ArrayPool{T}.Shared"/>. Successive reads fill the same buffer up to one chunk, or until
/// nothing more is ready; that buffer travels to the delivery and becomes one audio block.
/// </remarks>
internal sealed class Epoch
{
    #region Constants

    /// <summary>
    /// Most bytes of audio sent to the player in one chunk
    /// </summary>
    private const int ChunkBytes = 64 * 1024;

    /// <summary>
    /// Outputs between the chain and the delivery
    /// </summary>
    private const int OutputQueue = 4;

    #endregion

    #region Public methods

    /// <summary>
    /// Delivers the output until the end of the front, then ends the stream on the player
    /// </summary>
    /// <returns>Where the epoch ended</returns>
    /// <exception cref="InvalidOperationException">The chain, the delivery or the player failed</exception>
    public async Task<EpochOutcome> RunAsync()
    {
        try
        {
            Sink sink = new Sink(this, (int)this.Player.Capabilities().MaxAudioPayload);
            Delivery delivery = new Delivery(this, sink);
            Channel<Output> outputs = Channel.CreateBounded<Output>(new BoundedChannelOptions(OutputQueue)
            {
                SingleReader = true,
                SingleWriter = true,
            });
            // Each side stops the other when it fails
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(this.Cancel);
            using CancellationTokenSource failed = new CancellationTokenSource();
            // Wakes the chain when the delivery takes an output and so makes room for the next
            Notify room = new Notify();
            Task produced = this.RunProductionAsync(outputs.Writer, sink, room, stop, failed);
            Task delivered = RunDeliveryAsync(delivery, outputs, room, stop, failed.Token);
            await Task.WhenAll(produced, delivered).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            while (outputs.Reader.TryRead(out Output left))
                ArrayPool<byte>.Shared.Return(left.Data);
            if (produced.IsFaulted && failed.IsCancellationRequested)
                await produced;
            await delivered;
            await produced;
            return sink.End();
        }
        finally
        {
            this.Buffered?.TrySetResult(false);
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Reverses the bit order of every byte of <paramref name="bytes"/>, for LSB-first DSD: sixteen bytes at a time by
    /// swapping single bits, pairs and nibbles, the rest through <see cref="DsdReader.Reversed"/>
    /// </summary>
    /// <param name="bytes">The bytes to reverse in place</param>
    private static void ReverseBitOrder(Span<byte> bytes)
    {
        int index = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            Vector128<byte> bits = Vector128.Create((byte)0x55);
            Vector128<byte> pairs = Vector128.Create((byte)0x33);
            Vector128<byte> nibbles = Vector128.Create((byte)0x0F);
            ref byte start = ref MemoryMarshal.GetReference(bytes);
            for (; index <= bytes.Length - Vector128<byte>.Count; index += Vector128<byte>.Count)
            {
                Vector128<byte> value = Vector128.LoadUnsafe(ref start, (nuint)index);
                value = (Vector128.ShiftRightLogical(value, 1) & bits) | Vector128.ShiftLeft(value & bits, 1);
                value = (Vector128.ShiftRightLogical(value, 2) & pairs) | Vector128.ShiftLeft(value & pairs, 2);
                value = (Vector128.ShiftRightLogical(value, 4) & nibbles) | Vector128.ShiftLeft(value & nibbles, 4);
                value.StoreUnsafe(ref start, (nuint)index);
            }
        }
        byte[] reversed = DsdReader.Reversed;
        for (; index < bytes.Length; index++)
            bytes[index] = reversed[bytes[index]];
    }

    /// <summary>
    /// The chain side of the epoch: produces the outputs into <paramref name="outputs"/> and cancels
    /// <paramref name="failed"/> when it fails while <paramref name="stop"/> is not cancelled
    /// </summary>
    /// <param name="outputs">Where the outputs go</param>
    /// <param name="sink">The player side, whose frames the outputs are made of</param>
    /// <param name="room">Woken when the delivery takes an output</param>
    /// <param name="stop">Stops both sides</param>
    /// <param name="failed">Cancelled when the chain fails</param>
    private async Task RunProductionAsync(ChannelWriter<Output> outputs, Sink sink, Notify room, CancellationTokenSource stop, CancellationTokenSource failed)
    {
        // An Opus chain drops its discard itself, ahead of the encoder: the packets are sent whole
        OutputFrame? frame = sink.Frame;
        using Chunker block = new Chunker(
            outputs,
            sink.Wake,
            room,
            sink.ChunkBytes,
            frame,
            frame is null ? 0 : this.Discard / frame.Units * (ulong)frame.Bytes,
            stop.Token);
        try
        {
            await this.ProduceAsync(block, stop.Token);
        }
        catch
        {
            if (!stop.IsCancellationRequested)
                failed.Cancel();
            throw;
        }
        finally
        {
            outputs.TryComplete();
            sink.Wake.NotifyWaiters();
        }
    }

    /// <summary>
    /// The player side of the epoch: delivers the outputs of <paramref name="outputs"/> and cancels
    /// <paramref name="stop"/> when it fails
    /// </summary>
    /// <param name="delivery">The delivery of the epoch</param>
    /// <param name="outputs">The outputs of the chain</param>
    /// <param name="room">Woken at every output taken</param>
    /// <param name="stop">Stops both sides</param>
    /// <param name="failed">Cancelled when the chain fails</param>
    private static async Task RunDeliveryAsync(Delivery delivery, Channel<Output> outputs, Notify room, CancellationTokenSource stop, CancellationToken failed)
    {
        try
        {
            await delivery.RunAsync(outputs.Reader, room, failed);
        }
        catch
        {
            stop.Cancel();
            throw;
        }
        finally
        {
            outputs.Writer.TryComplete();
            delivery.ReturnQueue();
        }
    }

    /// <summary>
    /// Turns the front from the reader position into the output: native DSD is copied, anything else goes through
    /// one SoX process. The chain starts with the first data, so a front without audio produces nothing.
    /// </summary>
    /// <param name="block">The blocks the output goes into</param>
    /// <param name="cancel">Stops the reads of the front</param>
    private async Task ProduceAsync(Chunker block, CancellationToken cancel)
    {
        ulong unit = this.Buffer.Position;
        if (this.Command is not List<string> command)
        {
            await this.CopyFrontAsync(block, cancel);
            return;
        }
        byte[] input = ArrayPool<byte>.Shared.Rent(PipelineFormat.ReadBytes);
        SpawnedSox spawned;
        ChainProbe? probe;
        int first;
        try
        {
            while (true)
            {
                FrontRead read = await this.Buffer.ReadAsync(input.AsMemory(0, PipelineFormat.ReadBytes), cancel);
                if (read.Kind == FrontReadKind.Finished)
                {
                    ArrayPool<byte>.Shared.Return(input);
                    return;
                }
                if (read.Kind == FrontReadKind.Data)
                {
                    first = read.Bytes;
                    break;
                }
            }
            probe = this.Timeline.TrackAt(unit) is ulong trackId ? this.Meters.StartChain(trackId) : null;
            spawned = SoxChild.Spawn(command, probe, this.Logger);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(input);
            throw;
        }
        SoxChild child = spawned.Child;
        using (child)
        {
            // Set when the chain may have waited for its input: the next read of its output measures the source, not the chain
            StrongBox<int> inputWaited = new StrongBox<int>();
            JoinHandle writer = JoinHandle.Spawn(token => this.WriteChainAsync(spawned.Stdin, input, first, unit, probe, inputWaited, token), cancel);
            ExceptionDispatchInfo? delivery = null;
            try
            {
                await this.ForwardAsync(spawned.Stdout, block, probe, inputWaited);
            }
            catch (Exception error)
            {
                delivery = ExceptionDispatchInfo.Capture(error);
                writer.Abort();
            }
            ExceptionDispatchInfo? written = null;
            try
            {
                await PipelineProcess.JoinAsync(writer);
            }
            catch (Exception error)
            {
                written = ExceptionDispatchInfo.Capture(error);
            }
            Exit exit = await child.FinishAsync(delivery is not null);
            // A SoX that stops early truncates its output and breaks the pipe of the writer: its own error comes first
            if (delivery is not null
                && !cancel.IsCancellationRequested
                && !exit.Success
                && exit.Stderr.Contains("FAIL", StringComparison.Ordinal))
            {
                exit.Check("SoX chain");
            }
            delivery?.Throw();
            List<Clip> clipped = PipelineProcess.Clips(exit.Stderr);
            exit.Check("SoX chain");
            written?.Throw();
            probe?.Finish(clipped);
        }
    }

    /// <summary>
    /// Copies the front straight into the blocks, for native DSD; a block goes as it is when the front has nothing
    /// more ready
    /// </summary>
    /// <param name="block">The blocks the front goes into</param>
    /// <param name="cancel">Stops the reads of the front</param>
    private async Task CopyFrontAsync(Chunker block, CancellationToken cancel)
    {
        while (true)
        {
            FrontRead read;
            if (block.Pending && this.Buffer.TryRead(block.Target.Span) is FrontRead ready)
            {
                read = ready;
            }
            else
            {
                await block.FlushAsync();
                read = await this.Buffer.ReadAsync(block.Target, cancel);
            }
            if (read.Kind == FrontReadKind.Finished)
            {
                await block.FlushAsync();
                return;
            }
            if (read.Kind == FrontReadKind.Data)
                await block.AdvanceAsync(read.Bytes);
        }
    }

    /// <summary>
    /// Feeds the chain from the front: <paramref name="first"/> bytes of <paramref name="input"/>, read at front unit
    /// <paramref name="unit"/>, then the rest of the front, and closes its stdin at the end of the front
    /// </summary>
    /// <param name="stdin">The stdin of the chain</param>
    /// <param name="input">The buffer of the reads, returned at the end</param>
    /// <param name="first">Bytes of <paramref name="input"/> already read</param>
    /// <param name="unit">The front unit of the first read</param>
    /// <param name="probe">The measurements of the chain</param>
    /// <param name="inputWaited">Set when a read waited for the feeder</param>
    /// <param name="cancel">Stops the copy</param>
    private async Task WriteChainAsync(
        System.IO.Stream stdin,
        byte[] input,
        int first,
        ulong unit,
        ChainProbe? probe,
        StrongBox<int> inputWaited,
        CancellationToken cancel)
    {
        Front front = this.Plan.Front;
        await using (stdin)
        {
            try
            {
                if (front is Front.Dsd dsd)
                    await stdin.WriteAsync(StreamingDffHeader(dsd.BitRateHz), cancel);
                int bytes = first;
                while (bytes > 0)
                {
                    ulong units = front.Units((ulong)bytes);
                    unit += units;
                    await stdin.WriteAsync(input.AsMemory(0, bytes), cancel);
                    probe?.Read(units / (double)front.Rate);
                    bytes = await this.NextDataAsync(input, unit, probe, inputWaited, cancel);
                }
            }
            catch (OperationCanceledException)
            {
                if (!cancel.IsCancellationRequested)
                    throw;
                throw new InvalidOperationException("chain input cancelled");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(input);
            }
        }
    }

    /// <summary>
    /// Reads the front up to its next data for the chain; a track start on the way moves the measurements of the chain
    /// to that track
    /// </summary>
    /// <param name="input">Where the data goes</param>
    /// <param name="unit">The front unit of the reader</param>
    /// <param name="probe">The measurements of the chain</param>
    /// <param name="inputWaited">Set when a read waited for the feeder</param>
    /// <param name="cancel">Stops the reads</param>
    /// <returns>The bytes of data read; 0 at the end of the front</returns>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    private async ValueTask<int> NextDataAsync(byte[] input, ulong unit, ChainProbe? probe, StrongBox<int> inputWaited, CancellationToken cancel)
    {
        while (true)
        {
            FrontRead read = await this.Buffer.ReadAsync(input.AsMemory(0, PipelineFormat.ReadBytes), cancel);
            if (read.Waited)
                Volatile.Write(ref inputWaited.Value, 1);
            switch (read.Kind)
            {
                case FrontReadKind.Data:
                    return read.Bytes;
                // What SoX counts from here on belongs to the next track
                case FrontReadKind.Start:
                    if (probe is not null && this.Timeline.TrackAt(unit) is ulong trackId)
                        probe.NextTrack(trackId);
                    break;
                case FrontReadKind.Finished:
                    return 0;
            }
        }
    }

    /// <summary>
    /// The whole output of a chain, in whole frames, copied once into the blocks of <paramref name="block"/>
    /// </summary>
    /// <param name="stdout">The stdout of the chain</param>
    /// <param name="block">The blocks the output goes into</param>
    /// <param name="probe">The measurements of the chain</param>
    /// <param name="inputWaited">Set when the chain may have waited for its input</param>
    private async Task ForwardAsync(System.IO.Stream stdout, Chunker block, ChainProbe? probe, StrongBox<int> inputWaited)
    {
        SpeedMeter speed = new SpeedMeter(probe, inputWaited);
        // Every read of the pipe asks SoX for one whole segment of ReadBytes
        PipeReader pipe = PipeReader.Create(
            stdout,
            new StreamPipeReaderOptions(bufferSize: PipelineFormat.ReadBytes, minimumReadSize: PipelineFormat.ReadBytes));
        try
        {
            switch (Frame(this.Plan.Output))
            {
                case null:
                    await ForwardOpusAsync(pipe, block, speed, this.Plan.CodecDelay);
                    break;
                case OutputFrame frame when this.Plan.Output is AudioFormat.Dsd:
                    await this.ForwardDsdAsync(pipe, block, speed, (double)frame.Units / frame.Bytes / this.Plan.OutputRate);
                    break;
                case OutputFrame frame:
                    await ForwardPcmAsync(pipe, block, speed, frame.Bytes, (double)frame.Units / frame.Bytes / this.Plan.OutputRate);
                    break;
            }
        }
        finally
        {
            await pipe.CompleteAsync();
        }
    }

    /// <summary>
    /// The DFF output of a chain, its payload read straight into the blocks of <paramref name="block"/>
    /// </summary>
    /// <param name="pipe">The stdout of the chain</param>
    /// <param name="block">The blocks the payload goes into</param>
    /// <param name="speed">Measures the chain</param>
    /// <param name="secondsPerByte">Seconds of audio in one byte of output</param>
    /// <exception cref="InvalidOperationException">The epoch was cancelled, or the rate is not the negotiated one</exception>
    private async Task ForwardDsdAsync(PipeReader pipe, Chunker block, SpeedMeter speed, double secondsPerByte)
    {
        OpenedDsd opened;
        try
        {
            opened = await DsdReader.OpenPipeAsync(pipe.AsStream(), block.Cancel);
        }
        catch (OperationCanceledException)
        {
            if (!block.Cancel.IsCancellationRequested)
                throw;
            throw new InvalidOperationException("epoch cancelled");
        }
        using DsdReader reader = opened.Reader;
        if (PipelineFormat.OutputRate(opened.Format) != this.Plan.OutputRate)
            throw new InvalidOperationException("SoX DFF output rate does not match the negotiated DSD rate");
        while (true)
        {
            long started = Stopwatch.GetTimestamp();
            // The pipe is read ahead of the payload, so that the block goes as it is when SoX has nothing more ready;
            // the payload then goes straight into the block
            PipeRead ahead = await block.ReadAsync(pipe);
            if (ahead.Held)
                speed.HeldBack();
            pipe.AdvanceTo(ahead.Result.Buffer.Start);
            Memory<byte> target = block.Target;
            DsdRead read;
            try
            {
                read = await reader.ReadAsync(target);
            }
            catch (OperationCanceledException)
            {
                if (!block.Cancel.IsCancellationRequested)
                    throw;
                throw new InvalidOperationException("epoch cancelled");
            }
            if (read.Bytes == 0)
            {
                await block.FlushAsync();
                return;
            }
            speed.Read(read.Bytes * secondsPerByte, read.Bytes == target.Length, Stopwatch.GetElapsedTime(started));
            if (await block.AdvanceAsync(read.Bytes))
                speed.HeldBack();
        }
    }

    /// <summary>
    /// The PCM output of a chain, in whole frames of <paramref name="frameBytes"/>, copied into the blocks of
    /// <paramref name="block"/>
    /// </summary>
    /// <param name="pipe">The stdout of the chain</param>
    /// <param name="block">The blocks the output goes into</param>
    /// <param name="speed">Measures the chain</param>
    /// <param name="frameBytes">Bytes of one output frame</param>
    /// <param name="secondsPerByte">Seconds of audio in one byte of output</param>
    /// <exception cref="InvalidOperationException">The output ended inside a frame</exception>
    private static async Task ForwardPcmAsync(PipeReader pipe, Chunker block, SpeedMeter speed, int frameBytes, double secondsPerByte)
    {
        long carried = 0;
        while (true)
        {
            long started = Stopwatch.GetTimestamp();
            PipeRead read = await block.ReadAsync(pipe);
            if (read.Held)
                speed.HeldBack();
            ReadOnlySequence<byte> buffer = read.Result.Buffer;
            long count = buffer.Length - carried;
            if (count > 0)
                speed.Read(count * secondsPerByte, count == PipelineFormat.ReadBytes, Stopwatch.GetElapsedTime(started));
            long usable = buffer.Length / frameBytes * frameBytes;
            if (await block.CopyAsync(buffer.Slice(0, usable)))
                speed.HeldBack();
            // An incomplete frame stays in the pipe for the next read
            pipe.AdvanceTo(buffer.GetPosition(usable), buffer.End);
            carried = buffer.Length - usable;
            if (read.Result.IsCompleted)
            {
                if (carried > 0)
                    throw new InvalidOperationException("SoX stdout ended inside a PCM frame");
                await block.FlushAsync();
                return;
            }
        }
    }

    /// <summary>
    /// The Ogg Opus output of a chain: the header is checked against the pre-skip the epoch declared, the comments are
    /// skipped and every audio packet goes whole into the blocks of <paramref name="block"/>, with the units its TOC
    /// gives. The granule position of the last page tells the padding of the last packets, which the last block does
    /// not count.
    /// </summary>
    /// <param name="pipe">The stdout of the chain</param>
    /// <param name="block">The blocks the packets go into</param>
    /// <param name="speed">Measures the chain</param>
    /// <param name="codecDelay">The pre-skip the epoch declared to the player</param>
    /// <exception cref="InvalidOperationException">The output is not the Ogg Opus stream of the epoch, or it ended early</exception>
    private static async Task ForwardOpusAsync(PipeReader pipe, Chunker block, SpeedMeter speed, uint codecDelay)
    {
        OggOpusReader reader = new OggOpusReader(codecDelay);
        long carried = 0;
        while (true)
        {
            long started = Stopwatch.GetTimestamp();
            PipeRead read = await block.ReadAsync(pipe);
            if (read.Held)
                speed.HeldBack();
            ReadOnlySequence<byte> buffer = read.Result.Buffer;
            long count = buffer.Length - carried;
            ulong units = 0;
            bool held = false;
            while (reader.TryReadPage(ref buffer))
            {
                int offset = 0;
                foreach (PacketSize size in reader.Sizes)
                {
                    ReadOnlyMemory<byte> packet = reader.Packets.Slice(offset, size.Length);
                    offset += size.Length;
                    units += size.Units;
                    held |= await block.AppendPacketAsync(packet, size.Units);
                }
                // The block with the last packet goes now, before a read of the pipe can send it without its padding
                if (reader.Ended)
                    held |= await block.FinishAsync(reader.Padding);
            }
            if (count > 0)
                speed.Read((double)units / Conversion.Conversions.OpusRateHz, count == PipelineFormat.ReadBytes, Stopwatch.GetElapsedTime(started));
            if (held)
                speed.HeldBack();
            // An incomplete page stays in the pipe for the next read
            pipe.AdvanceTo(buffer.Start, buffer.End);
            carried = buffer.Length;
            if (read.Result.IsCompleted)
            {
                if (carried > 0 || !reader.Ended)
                    throw new InvalidOperationException("SoX Opus output ended before its last page");
                return;
            }
        }
    }

    /// <summary>
    /// A DFF header for a stereo DSD stream of unknown length at <paramref name="rate"/>
    /// </summary>
    /// <param name="rate">The DSD bit rate</param>
    /// <returns>The header, up to the start of the sound data</returns>
    private static byte[] StreamingDffHeader(uint rate)
    {
        byte[] header = new byte[130];
        Span<byte> bytes = header.AsSpan();
        "FRM8"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt64BigEndian(bytes.Slice(4), ulong.MaxValue);
        "DSD "u8.CopyTo(bytes.Slice(12));
        "FVER"u8.CopyTo(bytes.Slice(16));
        BinaryPrimitives.WriteUInt64BigEndian(bytes.Slice(20), 4);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.Slice(28), 0x0105_0000);
        "PROP"u8.CopyTo(bytes.Slice(32));
        BinaryPrimitives.WriteUInt64BigEndian(bytes.Slice(36), 74);
        "SND "u8.CopyTo(bytes.Slice(44));
        "FS  "u8.CopyTo(bytes.Slice(48));
        BinaryPrimitives.WriteUInt64BigEndian(bytes.Slice(52), 4);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.Slice(60), rate);
        "CHNL"u8.CopyTo(bytes.Slice(64));
        BinaryPrimitives.WriteUInt64BigEndian(bytes.Slice(68), 10);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.Slice(76), 2);
        "SLFTSRGT"u8.CopyTo(bytes.Slice(78));
        "CMPR"u8.CopyTo(bytes.Slice(86));
        BinaryPrimitives.WriteUInt64BigEndian(bytes.Slice(90), 20);
        "DSD \x0enot compressed\0"u8.CopyTo(bytes.Slice(98));
        "DSD "u8.CopyTo(bytes.Slice(118));
        BinaryPrimitives.WriteUInt64BigEndian(bytes.Slice(122), ulong.MaxValue);
        return header;
    }

    /// <summary>
    /// Bytes and units of one output frame
    /// </summary>
    /// <param name="format">The output format</param>
    /// <returns>The bytes and the units of one frame; <see langword="null"/> for Opus, whose packets have no fixed size</returns>
    /// <exception cref="InvalidOperationException">The format is invalid</exception>
    private static OutputFrame? Frame(AudioFormat format)
    {
        if (format is AudioFormat.Opus)
            return null;
        uint units = format is AudioFormat.Pcm ? 1u : 8u;
        if (format.DataLengthForUnits(units, out long length) is TypeError error)
            throw new InvalidOperationException(error.Describe());
        return new OutputFrame((int)length, units);
    }

    #endregion

    #region Properties

    /// <summary>
    /// The command line of the chain, see <see cref="StreamPlan.Command"/>; <see langword="null"/> for native DSD
    /// </summary>
    public required List<string>? Command { get; init; }

    /// <summary>
    /// The chain the epoch runs
    /// </summary>
    public required StreamPlan Plan { get; init; }

    /// <summary>
    /// The front it reads
    /// </summary>
    public required FrontBuffer Buffer { get; init; }

    /// <summary>
    /// The tracks of the front
    /// </summary>
    public required Timeline Timeline { get; init; }

    /// <summary>
    /// The player it plays on
    /// </summary>
    public required PlayerHandle Player { get; init; }

    /// <summary>
    /// The epoch number
    /// </summary>
    public required WireU64 Number { get; init; }

    /// <summary>
    /// Output position of the first unit sent
    /// </summary>
    public required ulong StartPosition { get; init; }

    /// <summary>
    /// Output units produced and dropped before the first one sent
    /// </summary>
    public required ulong Discard { get; init; }

    /// <summary>
    /// Completed with <see langword="true"/> when the player holds enough audio to start, or with
    /// <see langword="false"/> when the epoch ends before
    /// </summary>
    public required TaskCompletionSource<bool>? Buffered { get; init; }

    /// <summary>
    /// The measurements of the stream
    /// </summary>
    public required StreamMeters Meters { get; init; }

    /// <summary>
    /// The log of the player
    /// </summary>
    public required ILogger Logger { get; init; }

    /// <summary>
    /// Stops the epoch
    /// </summary>
    public required CancellationToken Cancel { get; init; }

    #endregion

    #region Nested classes

    /// <summary>
    /// The block being filled for the delivery, from a buffer rented from <see cref="ArrayPool{T}.Shared"/>: reads go
    /// straight into it, in whole frames, past the output that the start of the epoch drops; Opus packets go in whole,
    /// each after its length. A full block goes to the delivery at once, a partial one when nothing more is ready.
    /// </summary>
    private sealed class Chunker : IDisposable
    {
        #region Fields

        /// <summary>
        /// Where the blocks go
        /// </summary>
        private readonly ChannelWriter<Output> _outputs;

        /// <summary>
        /// Woken at every block handed over
        /// </summary>
        private readonly Notify _delivery;

        /// <summary>
        /// Woken when the delivery takes a block, while a block waits for room
        /// </summary>
        private readonly Notify _room;

        /// <summary>
        /// The size of a full block, in whole frames
        /// </summary>
        private readonly int _chunkBytes;

        /// <summary>
        /// The frame of the output; <see langword="null"/> for Opus, whose blocks count the units of their packets
        /// </summary>
        private readonly OutputFrame? _frame;

        /// <summary>
        /// Stops the hand-off to the delivery
        /// </summary>
        private readonly CancellationToken _cancel;

        /// <summary>
        /// The buffer of the block being filled, rented at the first read into it
        /// </summary>
        private byte[]? _data;

        /// <summary>
        /// Bytes of <see cref="_data"/> filled
        /// </summary>
        private int _filled;

        /// <summary>
        /// Bytes still to drop
        /// </summary>
        private ulong _discard;

        /// <summary>
        /// Units of the Opus packets in the block
        /// </summary>
        private uint _units;

        #endregion

        #region Constructor

        /// <summary>
        /// Blocks of <paramref name="chunkBytes"/> for <paramref name="outputs"/>, after the first
        /// <paramref name="discard"/> bytes of output, in whole frames, are dropped
        /// </summary>
        /// <param name="outputs">Where the blocks go</param>
        /// <param name="delivery">Woken at every block handed over</param>
        /// <param name="room">Woken when the delivery takes a block</param>
        /// <param name="chunkBytes">The size of a full block, in whole frames</param>
        /// <param name="frame">The frame of the output; <see langword="null"/> for Opus</param>
        /// <param name="discard">Bytes of output to drop first</param>
        /// <param name="cancel">Stops the hand-off to the delivery</param>
        public Chunker(ChannelWriter<Output> outputs, Notify delivery, Notify room, int chunkBytes, OutputFrame? frame, ulong discard, CancellationToken cancel)
        {
            this._outputs = outputs;
            this._delivery = delivery;
            this._room = room;
            this._chunkBytes = chunkBytes;
            this._frame = frame;
            this._discard = discard;
            this._cancel = cancel;
        }

        #endregion

        #region Public methods

        /// <summary>
        /// Takes <paramref name="bytes"/> read into <see cref="Target"/>
        /// </summary>
        /// <param name="bytes">The bytes read</param>
        /// <returns>Whether the delivery held back the block they completed</returns>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        public async ValueTask<bool> AdvanceAsync(int bytes)
        {
            if (this._discard > 0)
            {
                this._discard -= (ulong)bytes;
                return false;
            }
            this._filled += bytes;
            return this._filled == this._chunkBytes && await this.FlushAsync();
        }

        /// <summary>
        /// Copies <paramref name="source"/>, whole frames, into the blocks
        /// </summary>
        /// <param name="source">The output to copy</param>
        /// <returns>Whether the delivery held a block back</returns>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        public async ValueTask<bool> CopyAsync(ReadOnlySequence<byte> source)
        {
            long dropped = (long)Math.Min(this._discard, (ulong)source.Length);
            this._discard -= (ulong)dropped;
            source = source.Slice(dropped);
            bool held = false;
            while (!source.IsEmpty)
            {
                Memory<byte> target = this.Target;
                int size = (int)Math.Min(source.Length, target.Length);
                source.Slice(0, size).CopyTo(target.Span);
                source = source.Slice(size);
                held |= await this.AdvanceAsync(size);
            }
            return held;
        }

        /// <summary>
        /// Adds an Opus packet of <paramref name="units"/> after its length; a block without room for it goes to the
        /// delivery first
        /// </summary>
        /// <param name="packet">The packet</param>
        /// <param name="units">The units it decodes to</param>
        /// <returns>Whether the delivery held back the block that had no room</returns>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        public async ValueTask<bool> AppendPacketAsync(ReadOnlyMemory<byte> packet, uint units)
        {
            int bytes = sizeof(ushort) + packet.Length;
            if (bytes > this._chunkBytes)
                throw new InvalidOperationException("Opus packet is larger than the player payload");
            bool held = this._filled + bytes > this._chunkBytes && await this.FlushAsync();
            this._data ??= ArrayPool<byte>.Shared.Rent(this._chunkBytes);
            BinaryPrimitives.WriteUInt16BigEndian(this._data.AsSpan(this._filled), (ushort)packet.Length);
            packet.Span.CopyTo(this._data.AsSpan(this._filled + sizeof(ushort)));
            this._filled += bytes;
            this._units += units;
            return held;
        }

        /// <summary>
        /// Sends the block with the last Opus packets, without the <paramref name="padding"/> units at their end
        /// </summary>
        /// <param name="padding">Units the last packets decode to past the end of the stream</param>
        /// <returns>Whether the delivery held the block back</returns>
        /// <exception cref="InvalidOperationException">The padding is not shorter than the block</exception>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        public async ValueTask<bool> FinishAsync(ulong padding)
        {
            if (padding >= this._units)
                throw new InvalidOperationException("Opus padding is longer than the last block");
            this._units -= (uint)padding;
            return await this.FlushAsync();
        }

        /// <summary>
        /// Reads <paramref name="pipe"/>; when it has nothing ready, the block goes to the delivery as it is first
        /// </summary>
        /// <param name="pipe">The stdout of the chain</param>
        /// <returns>The read, and whether the delivery held the block back</returns>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        public async ValueTask<PipeRead> ReadAsync(PipeReader pipe)
        {
            ValueTask<ReadResult> reading = pipe.ReadAsync(this._cancel);
            bool held = false;
            if (!reading.IsCompleted)
            {
                try
                {
                    held = await this.FlushAsync();
                }
                catch
                {
                    // The epoch is stopping: the read in progress ends before the pipe is released
                    await ((Task)reading.AsTask()).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    throw;
                }
            }
            try
            {
                return new PipeRead(await reading, held);
            }
            catch (OperationCanceledException)
            {
                if (!this._cancel.IsCancellationRequested)
                    throw;
                throw new InvalidOperationException("epoch cancelled");
            }
        }

        /// <summary>
        /// Hands the block to the delivery unless the epoch is cancelled. An empty block stays.
        /// </summary>
        /// <returns>Whether the delivery held it back for want of room</returns>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
        public async ValueTask<bool> FlushAsync()
        {
            if (this._filled == 0)
                return false;
            uint units = this._frame is OutputFrame frame ? checked((uint)((ulong)(this._filled / frame.Bytes) * frame.Units)) : this._units;
            Output output = new Output(this._data!, this._filled, units);
            this._data = null;
            this._filled = 0;
            this._units = 0;
            bool held = false;
            while (true)
            {
                // Taken before the queue is tried: an output taken from here on ends the wait below at once
                ulong seen = this._room.Version;
                if (this._outputs.TryWrite(output))
                {
                    this._delivery.NotifyWaiters();
                    return held;
                }
                held = true;
                if (!await this._room.WaitAsync(seen, this._cancel))
                {
                    ArrayPool<byte>.Shared.Return(output.Data);
                    throw new InvalidOperationException("epoch cancelled");
                }
            }
        }

        /// <summary>
        /// Returns the buffer of a block that does not go to the delivery
        /// </summary>
        public void Dispose()
        {
            if (this._data is not null)
            {
                ArrayPool<byte>.Shared.Return(this._data);
                this._data = null;
            }
        }

        #endregion

        #region Properties

        /// <summary>
        /// Stops the hand-off to the delivery
        /// </summary>
        public CancellationToken Cancel => this._cancel;

        /// <summary>
        /// The block holds output
        /// </summary>
        public bool Pending => this._filled > 0;

        /// <summary>
        /// Where the next read goes: the rest of the block, or no more than what is still to drop
        /// </summary>
        public Memory<byte> Target
        {
            get
            {
                this._data ??= ArrayPool<byte>.Shared.Rent(this._chunkBytes);
                int space = this._chunkBytes - this._filled;
                return this._data.AsMemory(this._filled, this._discard > 0 ? (int)Math.Min(this._discard, (ulong)space) : space);
            }
        }

        #endregion
    }

    /// <summary>
    /// An output of the chain in a buffer rented from <see cref="ArrayPool{T}.Shared"/>
    /// </summary>
    /// <param name="Data">The buffer</param>
    /// <param name="Length">The bytes of <paramref name="Data"/> that hold the output</param>
    /// <param name="Units">The units the block declares</param>
    private readonly record struct Output(byte[] Data, int Length, uint Units);

    /// <summary>
    /// A read of the stdout of the chain
    /// </summary>
    /// <param name="Result">What the pipe holds</param>
    /// <param name="Held">The delivery held back the block flushed before the read</param>
    private readonly record struct PipeRead(ReadResult Result, bool Held);

    /// <summary>
    /// One output frame
    /// </summary>
    /// <param name="Bytes">Its bytes</param>
    /// <param name="Units">Its units</param>
    private sealed record OutputFrame(int Bytes, ulong Units);

    /// <summary>
    /// How fast a chain produces its output, from the reads that waited for it. While the delivery holds the output
    /// back, the chain fills the pipe: what the reads find there was produced while nobody waited, and they do not
    /// count until one returns less than it asked for, having emptied the pipe. A chain that waited for its input
    /// does not count either. The chain runs free, and so is measured, while the delivery and the player fill up: at
    /// the start of a stream and after a seek.
    /// </summary>
    private struct SpeedMeter
    {
        #region Fields

        /// <summary>
        /// Where the measurements go
        /// </summary>
        private readonly ChainProbe? _probe;

        /// <summary>
        /// Set when the chain may have waited for its input
        /// </summary>
        private readonly StrongBox<int> _inputWaited;

        /// <summary>
        /// The pipe may hold output produced while the server did not wait
        /// </summary>
        private bool _stale;

        #endregion

        #region Constructor

        /// <summary>
        /// A meter that reports to <paramref name="probe"/>
        /// </summary>
        /// <param name="probe">Where the measurements go</param>
        /// <param name="inputWaited">Set when the chain may have waited for its input</param>
        public SpeedMeter(ChainProbe? probe, StrongBox<int> inputWaited)
        {
            this._probe = probe;
            this._inputWaited = inputWaited;
        }

        #endregion

        #region Public methods

        /// <summary>
        /// A read returned <paramref name="seconds"/> of audio after <paramref name="waited"/>
        /// </summary>
        /// <param name="seconds">The seconds of audio returned</param>
        /// <param name="full">The read returned all it asked for</param>
        /// <param name="waited">The time the read waited</param>
        public void Read(double seconds, bool full, TimeSpan waited)
        {
            if (this._probe is null)
                return;
            this._probe.Written(seconds);
            if (Interlocked.Exchange(ref this._inputWaited.Value, 0) != 0)
            {
                this._stale = true;
                return;
            }
            if (this._stale)
            {
                this._stale = full;
                return;
            }
            this._probe.Produced(seconds, waited);
        }

        /// <summary>
        /// The delivery held an output back
        /// </summary>
        public void HeldBack() => this._stale = true;

        #endregion
    }

    /// <summary>
    /// The output of the chain on its way to the player: what the player has not taken yet waits here, less than two
    /// chunks
    /// </summary>
    private sealed class Delivery
    {
        #region Fields

        /// <summary>
        /// The epoch it delivers
        /// </summary>
        private readonly Epoch _epoch;

        /// <summary>
        /// The player side
        /// </summary>
        private readonly Sink _sink;

        /// <summary>
        /// The outputs waiting for credit, oldest first
        /// </summary>
        private readonly Queue<Output> _queue = new Queue<Output>();

        /// <summary>
        /// Output units per second
        /// </summary>
        private readonly ulong _rate;

        /// <summary>
        /// Bytes in <see cref="_queue"/>
        /// </summary>
        private int _queued;

        /// <summary>
        /// Units in <see cref="_queue"/>
        /// </summary>
        private ulong _queuedUnits;

        #endregion

        #region Constructor

        /// <summary>
        /// The delivery of <paramref name="epoch"/> through <paramref name="sink"/>
        /// </summary>
        /// <param name="epoch">The epoch it delivers</param>
        /// <param name="sink">The player side</param>
        public Delivery(Epoch epoch, Sink sink)
        {
            this._epoch = epoch;
            this._sink = sink;
            this._rate = epoch.Plan.OutputRate;
        }

        #endregion

        #region Public methods

        /// <summary>
        /// Takes the output of the chain and sends the queue to the player until the chain is done and the queue is
        /// empty. The cancellation of the epoch comes first, then a failed chain, then a new output, then the credit.
        /// </summary>
        /// <param name="outputs">The outputs of the chain</param>
        /// <param name="room">Woken at every output taken, for the chain waiting to hand over the next</param>
        /// <param name="failed">Cancelled when the chain fails</param>
        public async Task RunAsync(ChannelReader<Output> outputs, Notify room, CancellationToken failed)
        {
            CancellationToken cancel = this._epoch.Cancel;
            Notify wake = this._sink.Wake;
            using CancellationTokenSource stopped = CancellationTokenSource.CreateLinkedTokenSource(cancel, failed);
            bool open = true;
            while (true)
            {
                // Taken before the state is looked at: a change from here on ends the wait below at once
                ulong seen = wake.Version;
                this._epoch.Meters.SetQueued(this._queuedUnits, this._rate);
                if (!open && this._queue.Count == 0)
                    return;
                if (cancel.IsCancellationRequested)
                    throw new InvalidOperationException("epoch cancelled");
                if (failed.IsCancellationRequested)
                    throw new InvalidOperationException("epoch chain failed");
                bool accept = open && this._queued < this._sink.ChunkBytes;
                if (accept && outputs.TryRead(out Output output))
                {
                    room.NotifyWaiters();
                    this._queue.Enqueue(output);
                    this._queued += output.Length;
                    this._queuedUnits += output.Units;
                    continue;
                }
                if (accept && outputs.Completion.IsCompleted)
                {
                    open = false;
                    continue;
                }
                int chunk = this._queue.Count > 0 ? this._queue.Peek().Length : 0;
                if (chunk > 0 && this._sink.Ready(chunk))
                {
                    await this.SendAsync();
                    continue;
                }
                // Nothing is ready now: a new output, a message of the player or the end of the epoch wakes the wait
                await wake.WaitAsync(seen, stopped.Token);
            }
        }

        /// <summary>
        /// Returns the buffers of the outputs nobody will send
        /// </summary>
        public void ReturnQueue()
        {
            while (this._queue.TryDequeue(out Output output))
                ArrayPool<byte>.Shared.Return(output.Data);
            this._queued = 0;
            this._queuedUnits = 0;
        }

        #endregion

        #region Private methods

        /// <summary>
        /// Sends the oldest output to the player
        /// </summary>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
        private async ValueTask SendAsync()
        {
            Output output = this._queue.Dequeue();
            this._queued -= output.Length;
            this._queuedUnits -= output.Units;
            await this._sink.SendAsync(output.Data, output.Length, output.Units, this._epoch.Cancel);
        }

        #endregion
    }

    /// <summary>
    /// Output on its way to the player: credit, sequence and position
    /// </summary>
    private sealed class Sink
    {
        #region Fields

        /// <summary>
        /// The player the blocks go to
        /// </summary>
        private readonly PlayerHandle _player;

        /// <summary>
        /// The messages of the player, which wake the waits for credit through <see cref="Wake"/>
        /// </summary>
        private readonly PlayerEvents _receipts;

        /// <summary>
        /// The epoch the blocks belong to
        /// </summary>
        private readonly WireU64 _epoch;

        /// <summary>
        /// Reverses the bit order of every byte, for LSB-first DSD
        /// </summary>
        private readonly bool _reverse;

        /// <summary>
        /// The delivered units that are enough to call the player ready: one second
        /// </summary>
        private readonly ulong _bufferedUnits;

        /// <summary>
        /// Output position of the first unit of the epoch
        /// </summary>
        private readonly ulong _start;

        /// <summary>
        /// Told once that the player holds enough to start
        /// </summary>
        private TaskCompletionSource<bool>? _buffered;

        /// <summary>
        /// The sequence of the next block
        /// </summary>
        private ulong _sequence;

        /// <summary>
        /// The output position of the next block
        /// </summary>
        private ulong _position;

        /// <summary>
        /// Bytes sent so far
        /// </summary>
        private ulong _total;

        #endregion

        #region Constructor

        /// <summary>
        /// The sink of <paramref name="epoch"/> for a player that takes <paramref name="maxPayload"/> bytes per block
        /// </summary>
        /// <param name="epoch">The epoch the blocks belong to</param>
        /// <param name="maxPayload">The most bytes of one block the player takes</param>
        /// <exception cref="InvalidOperationException">The payload does not hold one output frame</exception>
        public Sink(Epoch epoch, int maxPayload)
        {
            this.Frame = Epoch.Frame(epoch.Plan.Output);
            int bytes = Math.Min(maxPayload, Epoch.ChunkBytes);
            this.ChunkBytes = this.Frame is OutputFrame frame ? bytes / frame.Bytes * frame.Bytes : bytes;
            if (this.ChunkBytes == 0)
                throw new InvalidOperationException("player payload is smaller than one output frame");
            this._player = epoch.Player;
            this._receipts = epoch.Player.Subscribe(this.Wake);
            this._epoch = epoch.Number;
            this._reverse = epoch.Plan.Output is AudioFormat.Dsd dsd && dsd.BitOrder == DsdBitOrder.LsbFirst;
            this._position = epoch.StartPosition;
            this._start = epoch.StartPosition;
            this._buffered = epoch.Buffered;
            this._bufferedUnits = epoch.Plan.OutputRate;
        }

        #endregion

        #region Public methods

        /// <summary>
        /// Whether the player's credit takes <paramref name="bytes"/> more now; when it does not, the next message of
        /// the player wakes <see cref="Wake"/>. First tells the stream, once, that the player is ready when it holds
        /// one second of output or when its credit accepts no more.
        /// </summary>
        /// <param name="bytes">The bytes of the next block</param>
        /// <returns>Whether the credit takes them</returns>
        /// <exception cref="InvalidOperationException">The credit failed</exception>
        public bool Ready(int bytes)
        {
            WireU64 required = new WireU64(this._total + (ulong)bytes);
            bool credit = this._player.HasCredit(this._epoch, required);
            if (this._buffered is not null && (this._position - this._start >= this._bufferedUnits || (this._total > 0 && !credit)))
                this.NotifyBuffered();
            try
            {
                return credit || this._player.TryCredit(this._receipts, this._epoch, required);
            }
            catch (PlayerHandleException error)
            {
                throw new InvalidOperationException($"player credit failed: {error.Message}");
            }
        }

        /// <summary>
        /// Sends one block of <paramref name="units"/> at the next sequence and position; the player takes over
        /// <paramref name="data"/>
        /// </summary>
        /// <param name="data">The buffer of the block</param>
        /// <param name="length">The bytes of <paramref name="data"/> that hold audio</param>
        /// <param name="units">The units the block declares</param>
        /// <param name="cancel">Stops the send</param>
        /// <exception cref="InvalidOperationException">The player refused the block</exception>
        [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder))]
        public async ValueTask SendAsync(byte[] data, int length, uint units, CancellationToken cancel)
        {
            if (this._reverse)
                ReverseBitOrder(data.AsSpan(0, length));
            try
            {
                await this._player.SendAudioAsync(
                    new AudioBlock(this._epoch, new WireU64(this._sequence), new WireU64(this._position), units, data, length),
                    this.Wake,
                    cancel);
            }
            catch (PlayerHandleException error)
            {
                throw new InvalidOperationException($"player audio failed: {error.Message}");
            }
            this._sequence++;
            this._position += units;
            this._total += (ulong)length;
        }

        /// <summary>
        /// Sends the end of stream after the last block
        /// </summary>
        /// <returns>Where the epoch ended</returns>
        /// <exception cref="InvalidOperationException">The player refused it</exception>
        public EpochOutcome End()
        {
            this.NotifyBuffered();
            try
            {
                this._player.EndOfStream(this._epoch, new WireU64(this._sequence), new WireU64(this._position));
            }
            catch (PlayerHandleException error)
            {
                throw new InvalidOperationException($"player end of stream failed: {error.Message}");
            }
            return new EpochOutcome(new WireU64(this._sequence), new WireU64(this._position), this._total);
        }

        #endregion

        #region Private methods

        /// <summary>
        /// Tells the stream, once, that the player holds enough to start
        /// </summary>
        private void NotifyBuffered()
        {
            this._buffered?.TrySetResult(true);
            this._buffered = null;
        }

        #endregion

        #region Properties

        /// <summary>
        /// Wakes the delivery: a new output, a message of the player, a free slot in the audio queue or the end of the
        /// player
        /// </summary>
        public Notify Wake { get; } = new Notify();

        /// <summary>
        /// One output frame; <see langword="null"/> for Opus, whose blocks hold whole packets
        /// </summary>
        public OutputFrame? Frame { get; }

        /// <summary>
        /// The most bytes of one block, in whole frames
        /// </summary>
        public int ChunkBytes { get; }

        #endregion
    }

    #endregion
}
