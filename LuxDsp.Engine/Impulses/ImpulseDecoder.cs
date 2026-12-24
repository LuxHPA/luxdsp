// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Common.BaseModels;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace LuxDsp.Engine.Impulses;

/// <summary>
/// Format of an uploaded impulse file, as the API names it
/// </summary>
public enum UploadFormat
{
    /// <summary>
    /// Coefficients as text, one line per tap
    /// </summary>
    Text,

    /// <summary>
    /// A WAV file, read by SoX
    /// </summary>
    Wav,
}

/// <summary>
/// Coefficients of every file channel, all of the same length, at their design rate
/// </summary>
/// <param name="SampleRateHz">The design rate</param>
/// <param name="Channels">The coefficients of each file channel</param>
internal sealed record DecodedImpulse(uint SampleRateHz, double[][] Channels);

/// <summary>
/// Uploaded impulse files decoded to per-channel coefficients
/// </summary>
internal static class ImpulseDecoder
{
    #region Static fields

    /// <summary>
    /// Time a SoX run that reads an uploaded WAV has to finish
    /// </summary>
    private static readonly TimeSpan s_decodeTimeout = TimeSpan.FromSeconds(10);

    #endregion

    #region Public methods

    /// <summary>
    /// Decodes an upload. Text holds one line per tap, with one coefficient per channel separated by commas,
    /// semicolons or blanks, and comments after <c>#</c>. A WAV is read by SoX when the engine is ready and one of
    /// its impulse jobs is free.
    /// </summary>
    /// <param name="engine">The engine that reads a WAV</param>
    /// <param name="storage">The storage the WAV is written to and SoX runs from</param>
    /// <param name="format">How to read the file</param>
    /// <param name="sampleRateHz">The rate of a text file; <see langword="null"/> for a WAV, which carries its own</param>
    /// <param name="body">The uploaded file</param>
    /// <param name="cancellation">Stops the decoding and kills SoX</param>
    /// <returns>The decoded impulse</returns>
    /// <exception cref="EngineError">The file cannot be decoded</exception>
    /// <exception cref="OperationCanceledException">The decoding was cancelled</exception>
    public static async Task<DecodedImpulse> DecodeAsync(
        SoxEngine engine,
        ImpulseStorage storage,
        UploadFormat format,
        uint? sampleRateHz,
        byte[] body,
        CancellationToken cancellation)
    {
        if (format == UploadFormat.Text)
        {
            uint rate = sampleRateHz ?? throw ImpulseLibrary.Invalid("sample_rate_required");
            return new DecodedImpulse(rate, DecodeText(body));
        }

        if (sampleRateHz is not null)
            throw ImpulseLibrary.Invalid("wav_rate_given");
        try
        {
            engine.EnsureReady();
        }
        catch (InvalidOperationException)
        {
            throw EngineError.Unprocessable("engine_unavailable");
        }
        await engine.ImpulseJobs.WaitAsync(cancellation);
        try
        {
            storage.EnsurePrivateDirectory(storage.LibraryDirectory);
            string temporary = Path.Combine(storage.LibraryDirectory, $".{Guid.NewGuid()}.upload");
            await storage.WriteNewPrivateAsync(temporary, body);
            try
            {
                return await DecodeWavAsync(engine, storage, temporary, cancellation);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        finally
        {
            engine.ImpulseJobs.Release();
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The coefficients of a text upload: one line per tap, with one coefficient per channel separated by commas,
    /// semicolons or blanks, and comments after <c>#</c>
    /// </summary>
    /// <param name="body">The uploaded file</param>
    /// <returns>The coefficients of each channel</returns>
    /// <exception cref="EngineError">The text is not a coefficient table</exception>
    private static double[][] DecodeText(byte[] body)
    {
        string source;
        try
        {
            source = new UTF8Encoding(false, true).GetString(body);
        }
        catch (DecoderFallbackException)
        {
            throw ImpulseLibrary.Invalid("text_encoding");
        }
        List<double>[] output = [];
        int lineNumber = 0;
        foreach (string line in ImpulseStorage.Lines(source))
        {
            lineNumber++;
            string content = line.Split('#')[0];
            List<string> values = new List<string>();
            int start = -1;
            for (int index = 0; index <= content.Length && values.Count <= ImpulseLibrary.MaxFileChannels; index++)
            {
                bool separator = index == content.Length || content[index] == ',' || content[index] == ';' || char.IsWhiteSpace(content[index]);
                if (separator && start >= 0)
                {
                    values.Add(content.Substring(start, index - start));
                    start = -1;
                }
                else if (!separator && start < 0)
                {
                    start = index;
                }
            }
            if (values.Count == 0)
                continue;
            if (values.Count > ImpulseLibrary.MaxFileChannels || (output.Length == 0 && !ImpulseLibrary.DefaultChannelMaps.ContainsKey(values.Count)))
                throw ImpulseLibrary.Invalid("channel_count");
            if (output.Length == 0)
                output = values.Select(_ => new List<double>()).ToArray();
            if (values.Count != output.Length)
                throw ImpulseLibrary.Invalid("text_columns_mismatch", new ErrorParameter("line", lineNumber), new ErrorParameter("columns", values.Count), new ErrorParameter("expected", output.Length));
            for (int channel = 0; channel < values.Count; channel++)
            {
                if (!double.TryParse(values[channel], NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                    throw ImpulseLibrary.Invalid("text_not_numeric", new ErrorParameter("line", lineNumber));
                output[channel].Add(value);
            }
            if (output[0].Count > ImpulseLibrary.MaxVariantTaps)
                throw ImpulseLibrary.Invalid("too_many_taps", new ErrorParameter("max", ImpulseLibrary.MaxVariantTaps));
        }
        if (output.Length == 0)
            throw ImpulseLibrary.Invalid("no_coefficients");
        return output.Select(channel => channel.ToArray()).ToArray();
    }

    /// <summary>
    /// The rate and the coefficients of the WAV upload stored at <paramref name="temporary"/>, read by SoX
    /// </summary>
    /// <param name="engine">The engine that reads the file</param>
    /// <param name="storage">The storage that runs SoX</param>
    /// <param name="temporary">The stored upload</param>
    /// <param name="cancellation">Kills SoX</param>
    /// <returns>The decoded impulse</returns>
    /// <exception cref="EngineError">The file is not a readable WAV with a channel count of <see cref="ImpulseLibrary.DefaultChannelMaps"/></exception>
    /// <exception cref="OperationCanceledException">The decoding was cancelled</exception>
    private static async Task<DecodedImpulse> DecodeWavAsync(SoxEngine engine, ImpulseStorage storage, string temporary, CancellationToken cancellation)
    {
        // The information mode detects the type from the content, it cannot be told one
        if ((await InfoAsync(engine, storage, temporary, "-t", cancellation)).Trim() != "wav")
            throw ImpulseLibrary.Invalid("not_wav");
        string rateText = await InfoAsync(engine, storage, temporary, "-r", cancellation);
        string channelsText = await InfoAsync(engine, storage, temporary, "-c", cancellation);
        if (!uint.TryParse(rateText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint rate))
            throw ImpulseLibrary.Invalid("wav_unreadable");
        if (!int.TryParse(channelsText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int channels))
            throw ImpulseLibrary.Invalid("wav_unreadable");
        if (!ImpulseLibrary.DefaultChannelMaps.ContainsKey(channels))
            throw ImpulseLibrary.Invalid("channel_count");
        SoxRun run = await storage.RunSoxAsync(
            engine.Path,
            ["-t", "wav", temporary, "-t", "f64", "-e", "floating-point", "-b", "64", "-L", "-"],
            ImpulseLibrary.MaxVariantTaps * channels * 8,
            s_decodeTimeout,
            cancellation);
        byte[] raw;
        switch (run)
        {
            case SoxRun.Output output:
                raw = output.Bytes;
                break;
            case SoxRun.Rejected:
                throw ImpulseLibrary.Invalid("wav_unreadable");
            case SoxRun.TooLarge:
                throw ImpulseLibrary.Invalid("too_many_taps", new ErrorParameter("max", ImpulseLibrary.MaxVariantTaps));
            default:
                throw ImpulseLibrary.Invalid("wav_timeout");
        }
        int frameBytes = 8 * channels;
        if (raw.Length == 0 || raw.Length % frameBytes != 0)
            throw ImpulseLibrary.Invalid("no_coefficients");
        int frames = raw.Length / frameBytes;
        double[][] result = new double[channels][];
        for (int channel = 0; channel < channels; channel++)
        {
            result[channel] = new double[frames];
            for (int frame = 0; frame < frames; frame++)
                result[channel][frame] = BinaryPrimitives.ReadDoubleLittleEndian(raw.AsSpan(frame * frameBytes + channel * 8, 8));
        }
        return new DecodedImpulse(rate, result);
    }

    /// <summary>
    /// The output of <c>sox --i</c> with <paramref name="flag"/> for the upload at <paramref name="temporary"/>
    /// </summary>
    /// <param name="engine">The engine that reads the file</param>
    /// <param name="storage">The storage that runs SoX</param>
    /// <param name="temporary">The stored upload</param>
    /// <param name="flag">The <c>sox --i</c> option of the requested information</param>
    /// <param name="cancellation">Kills SoX</param>
    /// <returns>The output, decoded as UTF-8</returns>
    /// <exception cref="EngineError">SoX rejects the file or returns invalid metadata</exception>
    private static async Task<string> InfoAsync(SoxEngine engine, ImpulseStorage storage, string temporary, string flag, CancellationToken cancellation)
    {
        SoxRun run = await storage.RunSoxAsync(engine.Path, ["--i", flag, temporary], 1024, s_decodeTimeout, cancellation);
        if (run is not SoxRun.Output output)
            throw ImpulseLibrary.Invalid("wav_unreadable");
        try
        {
            return new UTF8Encoding(false, true).GetString(output.Bytes);
        }
        catch (DecoderFallbackException)
        {
            throw ImpulseLibrary.Invalid("wav_unreadable");
        }
    }

    #endregion
}
