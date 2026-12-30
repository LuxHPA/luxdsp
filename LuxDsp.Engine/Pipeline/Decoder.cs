// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Sources;
using LuxDsp.Sources;
using LuxHPA.Protocol.Messages;
using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace LuxDsp.Engine.Pipeline;

/// <summary>
/// How SoX reads a source
/// </summary>
internal abstract record DecoderInput
{
    #region Constructor

    /// <summary>
    /// Only the nested inputs derive from it
    /// </summary>
    private DecoderInput()
    {
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// An encoded stream of this SoX type. SoX writes a WAV header first, which tells the rate; the data that follows
    /// is read until the end of the stream, whatever the header says about its length.
    /// </summary>
    /// <param name="SoxType">The SoX type of the stream</param>
    public sealed record Encoded(string SoxType) : DecoderInput;

    /// <summary>
    /// Integer PCM with this layout
    /// </summary>
    /// <param name="Layout">The layout the source declares</param>
    public sealed record Raw(PcmLayout Layout) : DecoderInput;

    #endregion
}

/// <summary>
/// A PCM source read by SoX to stereo float 64 at its own rate. It must end in <see cref="FinishAsync"/>, which stops
/// the SoX child and the task that feeds it.
/// </summary>
internal sealed class Decoder
{
    #region Constants

    /// <summary>
    /// Most bytes of the WAV header SoX writes before the <c>data</c> chunk
    /// </summary>
    private const ulong WaveHeaderLimit = 64 * 1024;

    #endregion

    #region Fields

    /// <summary>
    /// Counts the bytes received from the source
    /// </summary>
    private readonly TransportCounter _transport;

    /// <summary>
    /// The decoded samples SoX writes
    /// </summary>
    private readonly System.IO.Stream _stdout;

    /// <summary>
    /// The SoX child that decodes the source
    /// </summary>
    private readonly SoxChild _child;

    /// <summary>
    /// Feeds the source to SoX; returns the bytes received from it
    /// </summary>
    private readonly JoinHandle<ulong> _input;

    #endregion

    #region Constructor

    /// <summary>
    /// The decoder run by <paramref name="child"/> with <paramref name="args"/>, fed by <paramref name="input"/>
    /// </summary>
    /// <param name="args">The arguments SoX runs with, after the global options</param>
    /// <param name="command">The command line SoX runs with</param>
    /// <param name="transport">Counts the bytes received from the source</param>
    /// <param name="stdout">The decoded samples SoX writes</param>
    /// <param name="child">The SoX child that decodes the source</param>
    /// <param name="input">Feeds the source to SoX</param>
    private Decoder(List<string> args, List<string> command, TransportCounter transport, System.IO.Stream stdout, SoxChild child, JoinHandle<ulong> input)
    {
        this.Args = args;
        this.Command = command;
        this._transport = transport;
        this._stdout = stdout;
        this._child = child;
        this._input = input;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Starts SoX on <paramref name="source"/> read as <paramref name="kind"/> and feeds it in the background; an
    /// encoded source is open once its WAV header is read. The decoder owns the source.
    /// </summary>
    /// <param name="sox">The SoX to run</param>
    /// <param name="source">The source to decode</param>
    /// <param name="kind">How SoX reads the source</param>
    /// <param name="logger">The log of the player</param>
    /// <param name="cancel">Stops the feed and the read of the header</param>
    /// <returns>The open decoder</returns>
    /// <exception cref="InvalidOperationException">SoX could not start or did not decode the stream</exception>
    /// <exception cref="IOException">The header could not be read</exception>
    public static async Task<Decoder> OpenAsync(Invocation sox, TrackSource source, DecoderInput kind, ILogger logger, CancellationToken cancel)
    {
        List<string> args = DecodeArgs(kind);
        List<string> command = sox.Command(args);
        SpawnedSox spawned;
        try
        {
            spawned = SoxChild.Spawn(command, null, logger);
        }
        catch
        {
            source.Dispose();
            throw;
        }
        SoxChild child = spawned.Child;
        JoinHandle<ulong> input = JoinHandle<ulong>.Spawn(token => FeedAsync(source, spawned.Stdin, token), cancel);
        Decoder decoder = new Decoder(args, command, source.Transport, spawned.Stdout, child, input);
        if (kind is DecoderInput.Raw raw)
        {
            decoder.Rate = raw.Layout.Rate;
            return decoder;
        }
        try
        {
            decoder.Rate = await WaveRateAsync(spawned.Stdout, cancel);
            return decoder;
        }
        catch (Exception error)
        {
            // SoX's own message says why the stream could not be decoded
            input.Abort();
            string reason;
            try
            {
                reason = (await child.FinishAsync(true)).Stderr.Trim();
            }
            catch (InvalidOperationException)
            {
                // A child that could not be reaped gives no reason
                reason = string.Empty;
            }
            child.Dispose();
            await PipelineProcess.JoinWithinAsync(input, PipelineProcess.ProcessCleanupBudget);
            if (!string.IsNullOrEmpty(reason))
                throw new InvalidOperationException($"SoX decoder failed: {reason}");
            if (error is OperationCanceledException)
                throw new InvalidOperationException("decoder cancelled");
            throw;
        }
    }

    /// <summary>
    /// Reads decoded samples
    /// </summary>
    /// <param name="buffer">Where the samples go</param>
    /// <param name="cancel">Stops the read</param>
    /// <returns>The bytes read; zero at the end of the stream</returns>
    /// <exception cref="InvalidOperationException"><paramref name="cancel"/> was cancelled</exception>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel)
    {
        try
        {
            return await this._stdout.ReadAsync(buffer, cancel);
        }
        catch (OperationCanceledException)
        {
            if (!cancel.IsCancellationRequested)
                throw;
            throw new InvalidOperationException("decoder cancelled");
        }
    }

    /// <summary>
    /// Reaps the decoder; after the whole output was read, a failed exit is an error
    /// </summary>
    /// <param name="terminate">Kill SoX and stop the feed first</param>
    /// <returns>The bytes received from the source, 0 when <paramref name="terminate"/></returns>
    /// <exception cref="InvalidOperationException">SoX failed, or could not be reaped</exception>
    public async Task<ulong> FinishAsync(bool terminate)
    {
        try
        {
            if (terminate)
                this._input.Abort();
            Exception? input = null;
            ulong bytes = 0;
            try
            {
                bytes = await PipelineProcess.JoinAsync(this._input);
            }
            catch (Exception error)
            {
                input = error;
            }
            Exit exit = await this._child.FinishAsync(terminate);
            if (terminate)
                return 0;
            exit.Check("SoX decoder");
            if (input is not null)
                ExceptionDispatchInfo.Throw(input);
            return bytes;
        }
        finally
        {
            this._child.Dispose();
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The arguments that make SoX decode a source read as <paramref name="kind"/> to stereo float 64: raw PCM at its
    /// own rate, an encoded stream as WAV, whose header tells the rate
    /// </summary>
    /// <param name="kind">How SoX reads the source</param>
    /// <returns>The arguments after the global options</returns>
    private static List<string> DecodeArgs(DecoderInput kind)
    {
        List<string> args;
        if (kind is DecoderInput.Raw raw)
        {
            PcmLayout layout = raw.Layout;
            string rate = layout.Rate.ToString(CultureInfo.InvariantCulture);
            args =
            [
                "-D", "-t", "raw", "-e", "signed-integer",
                "-b", layout.Bits.ToString(CultureInfo.InvariantCulture),
                "-c", layout.Channels.ToString(CultureInfo.InvariantCulture),
                "-r", rate,
                layout.Endianness == Endianness.Little ? "-L" : "-B",
                "-", "-t", "f64", "-r", rate, "-c", "2", "-L", "-",
            ];
            if (layout.Channels == 1)
            {
                args.AddRange(["channels", "2"]);
            }
            else if (layout.Channels > 2)
            {
                // `gain -h` attenuates by the largest row sum of the position matrix of `channels`, so the mix peaks at full scale
                args.AddRange(["gain", "-h", "channels", "2"]);
            }
        }
        else
        {
            args =
            [
                "-D", "-t", ((DecoderInput.Encoded)kind).SoxType, "-",
                "-t", "wav", "-e", "floating-point", "-b", "64", "-c", "2", "-",
                // `gain -h` attenuates by the largest row sum of the position matrix of `channels`, so the mix peaks at full scale
                "gain", "-h", "channels", "2",
            ];
        }
        return args;
    }

    /// <summary>
    /// Copies the source into the stdin of SoX until its end, then closes the stdin. <paramref name="cancel"/> also
    /// ends a wait of the source for its next bytes.
    /// </summary>
    /// <param name="source">The source</param>
    /// <param name="stdin">The stdin of SoX</param>
    /// <param name="cancel">Stops the copy</param>
    /// <returns>The bytes received from the source</returns>
    private static async Task<ulong> FeedAsync(TrackSource source, System.IO.Stream stdin, CancellationToken cancel)
    {
        using (source)
        await using (stdin)
        using (cancel.UnsafeRegister(static state => ((TrackSource)state!).Abort(), source))
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(PipelineFormat.SourceReadBytes);
            try
            {
                while (true)
                {
                    int count;
                    try
                    {
                        count = await source.ReadAsync(buffer.AsMemory(0, PipelineFormat.SourceReadBytes));
                    }
                    catch (Exception error)
                    {
                        if (!((error is TimeoutException || error is OperationCanceledException) && cancel.IsCancellationRequested))
                            throw;
                        throw new InvalidOperationException("decoder input cancelled");
                    }
                    if (count == 0)
                        return source.TransportBytes;
                    try
                    {
                        await stdin.WriteAsync(buffer.AsMemory(0, count), cancel);
                    }
                    catch (OperationCanceledException)
                    {
                        if (!cancel.IsCancellationRequested)
                            throw;
                        throw new InvalidOperationException("decoder input cancelled");
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    /// <summary>
    /// Reads the WAV header SoX writes up to the <c>data</c> chunk, checking the stereo float 64 format
    /// </summary>
    /// <param name="reader">The stdout of SoX</param>
    /// <param name="cancel">Stops the reads</param>
    /// <returns>The rate of the decoded samples</returns>
    private static async Task<uint> WaveRateAsync(System.IO.Stream reader, CancellationToken cancel)
    {
        byte[] header = new byte[12];
        await reader.ReadExactlyAsync(header, cancel);
        if (!header.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !header.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidOperationException("SoX decoder did not emit a RIFF/WAVE stream");
        ulong consumed = 12;
        uint? rate = null;
        while (true)
        {
            await reader.ReadExactlyAsync(header.AsMemory(0, 8), cancel);
            consumed += 8;
            ulong length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
            if (header.AsSpan(0, 4).SequenceEqual("data"u8))
                return rate ?? throw new InvalidOperationException("SoX WAVE data precedes fmt");
            ulong padded = length + (length & 1);
            if (consumed + padded > WaveHeaderLimit)
                throw new InvalidOperationException("SoX WAVE header exceeds the bounded prefix");
            byte[] body = new byte[padded];
            await reader.ReadExactlyAsync(body, cancel);
            consumed += padded;
            if (header.AsSpan(0, 4).SequenceEqual("fmt "u8))
            {
                if (length < 16)
                    throw new InvalidOperationException("unsupported SoX WAVE fmt chunk");
                ushort encoding = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(0, 2));
                ushort channels = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2, 2));
                uint sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4, 4));
                ushort bits = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(14, 2));
                if ((encoding != 3 && encoding != 0xfffe) || channels != 2 || sampleRate == 0 || bits != 64)
                    throw new InvalidOperationException("unexpected SoX decoded WAVE tuple");
                rate = sampleRate;
            }
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// The rate of the decoded samples
    /// </summary>
    public uint Rate { get; private set; }

    /// <summary>
    /// The arguments SoX runs with, after the global options
    /// </summary>
    public List<string> Args { get; }

    /// <summary>
    /// The command line SoX runs with, see <see cref="Invocation.Command"/>
    /// </summary>
    public List<string> Command { get; }

    /// <summary>
    /// Bytes received from the source so far
    /// </summary>
    public ulong TransportBytes => this._transport.Bytes;

    #endregion
}
