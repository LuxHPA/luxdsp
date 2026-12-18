// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Profiles;
using LuxHPA.Protocol;
using LuxHPA.Protocol.Messages;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace LuxDsp.Engine.SignalPath;

/// <summary>
/// What a stage of the signal path does
/// </summary>
public enum StepKind
{
    /// <summary>
    /// The file or stream that arrives from the source
    /// </summary>
    Source,

    /// <summary>
    /// A SoX process reads the source into float 64
    /// </summary>
    Decode,

    /// <summary>
    /// A rate conversion
    /// </summary>
    Resample,

    /// <summary>
    /// The headroom gain of the profile
    /// </summary>
    Headroom,

    /// <summary>
    /// An equalizer band of the profile
    /// </summary>
    Equalizer,

    /// <summary>
    /// A FIR filter of the profile
    /// </summary>
    Fir,

    /// <summary>
    /// A gain of the profile
    /// </summary>
    Gain,

    /// <summary>
    /// A delay of the profile
    /// </summary>
    Delay,

    /// <summary>
    /// A crossfeed of the profile
    /// </summary>
    Crossfeed,

    /// <summary>
    /// An equalizer curve of the profile
    /// </summary>
    Firfit,

    /// <summary>
    /// A biquad of the profile given by its coefficients
    /// </summary>
    Biquad,

    /// <summary>
    /// The delay that aligns the channels to the slowest FIR
    /// </summary>
    Align,

    /// <summary>
    /// The trailing silence that lets the FIR delay out
    /// </summary>
    Pad,

    /// <summary>
    /// The dither to the output depth
    /// </summary>
    Dither,

    /// <summary>
    /// The modulator that produces DSD
    /// </summary>
    Modulate,

    /// <summary>
    /// The Opus encoder of the SoX process, at its bit rate
    /// </summary>
    Encode,

    /// <summary>
    /// The SoX process of the chain writes the output format: the PCM integer at the depth the player declares, the
    /// DSD bitstream, or the Opus packets
    /// </summary>
    Write,

    /// <summary>
    /// The format the server delivers to the player
    /// </summary>
    Transport,

    /// <summary>
    /// The format the player opened on the device
    /// </summary>
    Device,

    /// <summary>
    /// The volume of the player
    /// </summary>
    Volume,
}

/// <summary>
/// The signal format at the output of a stage
/// </summary>
public abstract record StepFormat
{
    #region Internal methods

    /// <summary>
    /// Stereo float 64 at <paramref name="sampleRateHz"/>, the format the chain computes in
    /// </summary>
    /// <param name="sampleRateHz">The sample rate</param>
    /// <returns>The format</returns>
    internal static StepFormat Float(uint sampleRateHz) => new Pcm(sampleRateHz, PcmSampleType.Float, 64, PipelineFormat.OutputChannels);

    /// <summary>
    /// The step format of a PCM or DSD format of the protocol; an Opus format leaves out the bit rate, which only the
    /// chain knows
    /// </summary>
    /// <param name="format">The audio format</param>
    /// <returns>The step format</returns>
    internal static StepFormat Of(AudioFormat format) => format switch
    {
        AudioFormat.Pcm pcm => new Pcm(pcm.SampleRateHz, pcm.SampleType, pcm.ValidBits, pcm.Channels),
        AudioFormat.Dsd dsd => new Dsd(dsd.BitRateHz, dsd.Channels),
        _ => throw new InvalidOperationException("unknown audio format"),
    };

    #endregion

    #region Properties

    /// <summary>
    /// The sample rate, or the bit rate for DSD
    /// </summary>
    internal uint Rate => this switch
    {
        Pcm pcm => pcm.SampleRateHz,
        Dsd dsd => dsd.BitRateHz,
        Opus opus => opus.SampleRateHz,
        _ => throw new InvalidOperationException("unknown step format"),
    };

    #endregion

    #region Nested classes

    /// <summary>
    /// PCM samples
    /// </summary>
    /// <param name="SampleRateHz">The sample rate</param>
    /// <param name="SampleType">Integer or float samples</param>
    /// <param name="Bits">The valid bits of a sample; 0 when the source does not tell</param>
    /// <param name="Channels">The channels</param>
    public sealed record Pcm(uint SampleRateHz, PcmSampleType SampleType, ushort Bits, ushort Channels) : StepFormat;

    /// <summary>
    /// The DSD bitstream
    /// </summary>
    /// <param name="BitRateHz">The bit rate per channel</param>
    /// <param name="Channels">The channels</param>
    public sealed record Dsd(uint BitRateHz, ushort Channels) : StepFormat;

    /// <summary>
    /// Opus packets
    /// </summary>
    /// <param name="SampleRateHz">The rate they decode to</param>
    /// <param name="Channels">The channels</param>
    /// <param name="BitrateKbps">The bit rate the encoder aims at</param>
    public sealed record Opus(uint SampleRateHz, ushort Channels, uint BitrateKbps) : StepFormat;

    #endregion
}

/// <summary>
/// One stage of the signal path
/// </summary>
/// <param name="Kind">What the stage does</param>
/// <param name="Params">The main parameters of the stage</param>
/// <param name="Effects">The step's SoX effects, exactly as the process receives them</param>
/// <param name="Args">
/// The arguments of the SoX process the step stands for, exactly as it receives them after the global options of
/// the engine: the reading of the source, and the chain with all its effects on its write step. Empty for the other
/// steps.
/// </param>
/// <param name="Output">The signal format at the step's output</param>
public sealed record SignalStep(
    StepKind Kind,
    JsonObject Params,
    IReadOnlyList<IReadOnlyList<string>> Effects,
    IReadOnlyList<string> Args,
    StepFormat Output)
{
    #region Properties

    /// <summary>
    /// The command line of the SoX process the step stands for, exactly as the process starts, see
    /// <see cref="Invocation.Command"/>: the reading of the source, and on the write step the chain of the playing
    /// epoch. Empty for the other steps, and for the write step until the epoch is prepared.
    /// </summary>
    public IReadOnlyList<string> Command { get; init; } = [];

    #endregion
}

/// <summary>
/// Clipped samples of the current track at one step of the path
/// </summary>
/// <param name="Step">Index of the step in the path</param>
/// <param name="Samples">The clipped samples</param>
public sealed record StepClip(int Step, ulong Samples);

/// <summary>
/// How the server reads the source
/// </summary>
internal abstract record Reading
{
    /// <summary>
    /// A SoX process reads the source with these arguments
    /// </summary>
    /// <param name="Args">The arguments after the global options of the engine</param>
    /// <param name="Command">The command line, see <see cref="Invocation.Command"/></param>
    public sealed record Decoder(IReadOnlyList<string> Args, IReadOnlyList<string> Command) : Reading;

    /// <summary>
    /// The DSD stream as is
    /// </summary>
    public sealed record Bitstream : Reading;
}

/// <summary>
/// What the player answered to the latest volume command
/// </summary>
/// <param name="LeftQ16_16">The left gain in Q16.16</param>
/// <param name="RightQ16_16">The right gain in Q16.16</param>
/// <param name="Device">The level the hardware control holds, as the player read it</param>
/// <param name="PlayerSilence">The player outputs silence for volume 0 itself</param>
internal sealed record AppliedVolume(int LeftQ16_16, int RightQ16_16, DeviceVolume? Device, bool PlayerSilence);

/// <summary>
/// The signal path: the stages a player's audio actually goes through, from the source to the DAC. The server
/// segment is built from the chain the epoch runs; the player segment from what the player declares in
/// <c>Prepared</c> and <c>VolumeApplied</c>.
/// </summary>
internal static class SignalPaths
{
    #region Constants

    /// <summary>
    /// The complexity of the Opus encoder of sox_ng2 when its compression factor has no fractional part: the highest
    /// </summary>
    private const int OpusComplexity = 10;

    #endregion

    #region Static fields

    /// <summary>
    /// The fields of an element that its step carries outside the parameters
    /// </summary>
    private static readonly string[] s_envelopeFields = ["id", "name", "bypass", "type"];

    #endregion

    #region Public methods

    /// <summary>
    /// The first stages: the source and its reading up to the front
    /// </summary>
    /// <param name="label">The name of the container</param>
    /// <param name="source">The source as the conversion sees it</param>
    /// <param name="reading">How the server reads the source</param>
    /// <returns>The source step, and the decode step when SoX reads the source</returns>
    public static List<SignalStep> SourceSteps(string label, Source source, Reading reading)
    {
        List<SignalStep> steps = new List<SignalStep>(3);
        StepFormat format;
        JsonObject parameters;
        switch (source)
        {
            case Source.Pcm pcm:
                format = new StepFormat.Pcm(pcm.SampleRateHz, PcmSampleType.SignedInteger, pcm.Bits ?? 0, PipelineFormat.OutputChannels);
                parameters = new JsonObject { ["container"] = label, ["bits_known"] = pcm.Bits is not null };
                break;
            case Source.Dsd dsd:
                format = new StepFormat.Dsd(dsd.BitRateHz, PipelineFormat.OutputChannels);
                parameters = new JsonObject { ["container"] = label };
                break;
            default:
                throw new InvalidOperationException("unknown source");
        }
        steps.Add(new SignalStep(StepKind.Source, parameters, [], [], format));
        if (reading is Reading.Decoder decoder)
            steps.Add(new SignalStep(StepKind.Decode, new JsonObject { ["decoder"] = "sox" }, [], decoder.Args, StepFormat.Float(format.Rate)) { Command = decoder.Command });

        return steps;
    }

    /// <summary>
    /// The stages the SoX process of an epoch runs for <paramref name="chain"/>, in order, up to the write of the
    /// output, whose arguments are the ones the process runs with; none for native DSD, which passes without a
    /// process
    /// </summary>
    /// <param name="chain">The compiled chain</param>
    /// <param name="front">The front the chain reads</param>
    /// <returns>The steps of the chain</returns>
    public static List<SignalStep> ChainSteps(RuntimeChain chain, Front front)
    {
        StepFormat format = front switch
        {
            Front.Pcm pcm => StepFormat.Float(pcm.RateHz),
            Front.Dsd dsd => new StepFormat.Dsd(dsd.BitRateHz, PipelineFormat.OutputChannels),
            _ => throw new InvalidOperationException("unknown front"),
        };
        List<SignalStep> steps = new List<SignalStep>();
        foreach (ConversionEffect effect in chain.Before)
        {
            format = ConversionFormat(effect.Action, format);
            steps.Add(ConversionStep(effect, format));
        }

        if (chain.Dsp is not null)
            steps.AddRange(ProfileSteps(chain.Dsp, format));

        foreach (ConversionEffect effect in chain.After)
        {
            format = ConversionFormat(effect.Action, format);
            steps.Add(ConversionStep(effect, format));
        }

        if (chain.NativeDsd)
            return steps;

        StepFormat written;
        if (chain.Output is AudioFormat.Opus opus && chain.OpusBitrateKbps is uint kbps)
        {
            written = new StepFormat.Opus(opus.SampleRateHz, opus.Channels, kbps);
            steps.Add(new SignalStep(StepKind.Encode, new JsonObject { ["bitrate_kbps"] = kbps, ["vbr"] = true, ["complexity"] = OpusComplexity }, [], [], written));
        }
        else
        {
            written = StepFormat.Of(chain.Output);
        }

        // Progress on stderr, the front on stdin, the output on stdout, then the effects
        List<string> args = ["-S", "-D", "-R"];
        if (front is Front.Pcm pcmFront)
        {
            args.AddRange(["-t", "f64", "-r", pcmFront.RateHz.ToString(CultureInfo.InvariantCulture), "-c", PipelineFormat.OutputChannels.ToString(CultureInfo.InvariantCulture), "-L", "-"]);
        }
        else
        {
            args.AddRange(["-t", "dff", "-"]);
        }

        JsonObject parameters;
        if (chain.Output is AudioFormat.Pcm output)
        {
            // SoX writes whole bytes: the integers that hold the valid bits
            ushort wireBits = output.WireBits();
            args.AddRange([
                "-t", "raw", "-e", "signed-integer",
                "-b", wireBits.ToString(CultureInfo.InvariantCulture),
                "-r", output.SampleRateHz.ToString(CultureInfo.InvariantCulture),
                "-c", output.Channels.ToString(CultureInfo.InvariantCulture),
                output.Endianness == Endianness.Little ? "-L" : "-B",
                "-",
            ]);
            parameters = new JsonObject { ["bits"] = wireBits };
        }
        else if (written is StepFormat.Opus encoded)
        {
            // A negative bit rate asks the encoder of sox_ng2 for variable bit rate, at its default complexity, the best
            args.AddRange([
                "-t", "opus",
                "-C", (-(int)encoded.BitrateKbps).ToString(CultureInfo.InvariantCulture),
                "-r", encoded.SampleRateHz.ToString(CultureInfo.InvariantCulture),
                "-c", encoded.Channels.ToString(CultureInfo.InvariantCulture),
                "-",
            ]);
            parameters = [];
        }
        else
        {
            args.AddRange(["-t", "dff", "-"]);
            parameters = [];
        }

        foreach (SignalStep step in steps)
        {
            foreach (IReadOnlyList<string> effect in step.Effects)
                args.AddRange(effect);
        }

        steps.Add(new SignalStep(StepKind.Write, parameters, [], args, written));
        return steps;
    }

    /// <summary>
    /// The server's last stage: the format delivered to the player, as the chain writes it, or as it is without a
    /// chain
    /// </summary>
    /// <param name="output">The format delivered</param>
    /// <param name="chain">The steps of the chain; empty for native DSD</param>
    /// <returns>The transport step</returns>
    public static SignalStep TransportStep(AudioFormat output, IReadOnlyList<SignalStep> chain) =>
        new SignalStep(StepKind.Transport, StepJson.Node(output)!.AsObject(), [], [], chain.Count > 0 ? chain[chain.Count - 1].Output : StepFormat.Of(output));

    /// <summary>
    /// The player segment: the open device and the volume. Software volume acts on the samples before the device,
    /// hardware volume in the DAC.
    /// </summary>
    /// <param name="device">The device the player opened</param>
    /// <param name="output">How the player drives it</param>
    /// <param name="volume">What the player answered to the latest volume command</param>
    /// <param name="transport">The format the server delivers</param>
    /// <returns>The device and volume steps, in the order the samples go through them</returns>
    public static List<SignalStep> PlayerSteps(DeviceInfo device, OutputDevice output, AppliedVolume? volume, AudioFormat transport)
    {
        ushort channels = transport switch
        {
            AudioFormat.Pcm pcm => pcm.Channels,
            AudioFormat.Dsd dsd => dsd.Channels,
            AudioFormat.Opus opus => opus.Channels,
            _ => throw new InvalidOperationException("unknown audio format"),
        };
        StepFormat format;
        switch (output.Format)
        {
            case DeviceFormat.Pcm pcm:
                format = new StepFormat.Pcm(
                    pcm.SampleRateHz,
                    pcm.Sample == DeviceSample.F32Le ? PcmSampleType.Float : PcmSampleType.SignedInteger,
                    SampleBits(pcm.Sample),
                    channels);
                break;
            case DeviceFormat.Dsd dsd:
                format = new StepFormat.Dsd(dsd.BitRateHz, channels);
                break;
            default:
                throw new InvalidOperationException("unknown device format");
        }
        SignalStep deviceStep = new SignalStep(
            StepKind.Device,
            new JsonObject
            {
                ["backend"] = StepJson.Node(device.Backend),
                ["device"] = device.Name ?? device.Id,
                ["format"] = StepJson.Node(output.Format),
                ["access"] = StepJson.Node(output.Access),
                ["delay_us"] = output.DelayUs,
            },
            [],
            [],
            format);

        // The samples carry the gain with software volume, which never plays DSD, and unity with fixed volume; a
        // hardware level is the one the player read from its control; volume 0 that the hardware does not mute is
        // silence the player outputs
        double? gainDb = null;
        if (volume is not null && (output.Volume == VolumeControl.Software || output.Volume == VolumeControl.Fixed))
        {
            double gain = (double)Math.Max(volume.LeftQ16_16, volume.RightQ16_16) / ProtocolLimits.UnityGainQ16_16;
            gainDb = gain > 0.0 ? 20.0 * Math.Log10(gain) : null;
        }

        SignalStep volumeStep = new SignalStep(
            StepKind.Volume,
            new JsonObject
            {
                ["control"] = StepJson.Node(output.Volume),
                ["left_q16_16"] = volume?.LeftQ16_16,
                ["right_q16_16"] = volume?.RightQ16_16,
                ["gain_db"] = StepJson.Node(gainDb),
                ["device"] = StepJson.Node(volume?.Device),
                ["player_silence"] = volume?.PlayerSilence == true,
            },
            [],
            [],
            format);
        return output.Volume == VolumeControl.Software ? [volumeStep, deviceStep] : [deviceStep, volumeStep];
    }

    /// <summary>
    /// The steps that clipped, from what SoX counted in the chain at <paramref name="chainStart"/> up to
    /// <paramref name="chainEnd"/> of <paramref name="steps"/>. SoX names the effect that clipped, or the output: an
    /// effect goes to the first step of the chain, after the one of the previous count, that runs it; SoX prints its
    /// counts in the order of the chain. The output goes to the write step, the last of the chain; the input to the
    /// first step of the chain.
    /// </summary>
    /// <param name="steps">The steps of the path</param>
    /// <param name="chainStart">Index of the first step of the chain</param>
    /// <param name="chainEnd">Index past the last step of the chain</param>
    /// <param name="clips">The counts SoX printed, in order</param>
    /// <returns>The clipped samples per step, in the order the steps first clipped</returns>
    public static List<StepClip> ClipSteps(IReadOnlyList<SignalStep> steps, int chainStart, int chainEnd, IReadOnlyList<Clip> clips)
    {
        int? last = chainEnd > chainStart ? chainEnd - 1 : null;
        int next = chainStart;
        List<StepClip> result = new List<StepClip>();
        foreach (Clip clip in clips)
        {
            if (clip.Samples == 0)
                continue;

            int? step;
            switch (clip.Source)
            {
                case ClipSource.Output:
                    step = last;
                    break;
                case ClipSource.Input:
                    step = chainEnd > chainStart ? chainStart : null;
                    break;
                case ClipSource.Effect effect:
                    // The count after the step that runs the effect starts past it
                    int? running = EffectStep(steps, chainStart, chainEnd, next, effect.Name);
                    if (running.HasValue)
                        next = running.Value + 1;
                    step = running ?? last;
                    break;
                default:
                    step = null;
                    break;
            }

            if (!step.HasValue)
                continue;

            int index = step.Value;
            int entry = result.FindIndex(existing => existing.Step == index);
            if (entry >= 0)
            {
                result[entry] = result[entry] with { Samples = result[entry].Samples + clip.Samples };
            }
            else
            {
                result.Add(new StepClip(index, clip.Samples));
            }
        }

        return result;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The first step of the chain that runs <paramref name="effect"/>, from <paramref name="next"/> to the end of the
    /// chain, then from its start
    /// </summary>
    /// <param name="steps">The steps of the path</param>
    /// <param name="chainStart">Index of the first step of the chain</param>
    /// <param name="chainEnd">Index past the last step of the chain</param>
    /// <param name="next">Index of the step after the one of the previous count</param>
    /// <param name="effect">The effect, as SoX names it</param>
    /// <returns>Index of the step, or <see langword="null"/> when no step of the chain runs the effect</returns>
    private static int? EffectStep(IReadOnlyList<SignalStep> steps, int chainStart, int chainEnd, int next, string effect)
    {
        for (int offset = 0; offset < (chainEnd - next) + (chainEnd - chainStart); offset++)
        {
            int candidate = next + offset < chainEnd ? next + offset : chainStart + offset - (chainEnd - next);
            if (steps[candidate].Effects.Any(running => running.Count > 0 && running[0] == effect))
                return candidate;
        }

        return null;
    }

    /// <summary>
    /// The valid bits a device sample carries
    /// </summary>
    /// <param name="sample">The device sample</param>
    /// <returns>The valid bits</returns>
    private static ushort SampleBits(DeviceSample sample) => sample switch
    {
        DeviceSample.S16Le => 16,
        DeviceSample.S16Be => 16,
        DeviceSample.S24PackedLe => 24,
        DeviceSample.S24PackedBe => 24,
        DeviceSample.S24In32Le => 24,
        _ => 32,
    };

    /// <summary>
    /// The format a conversion effect leaves the signal in
    /// </summary>
    /// <param name="action">What the effect does</param>
    /// <param name="input">The format before the effect</param>
    /// <returns>The format after it</returns>
    private static StepFormat ConversionFormat(ConversionAction action, StepFormat input) => action switch
    {
        ConversionAction.Resample resample => StepFormat.Float(resample.RateHz),
        ConversionAction.Dithered dithered => new StepFormat.Pcm(input.Rate, PcmSampleType.SignedInteger, dithered.Bits, PipelineFormat.OutputChannels),
        ConversionAction.Modulate => new StepFormat.Dsd(input.Rate, PipelineFormat.OutputChannels),
        _ => throw new InvalidOperationException("unknown conversion action"),
    };

    /// <summary>
    /// The step of a conversion effect
    /// </summary>
    /// <param name="effect">The conversion effect</param>
    /// <param name="output">The format after it</param>
    /// <returns>The step</returns>
    private static SignalStep ConversionStep(ConversionEffect effect, StepFormat output)
    {
        StepKind kind;
        JsonObject parameters;
        switch (effect.Action)
        {
            case ConversionAction.Resample resample:
                kind = StepKind.Resample;
                parameters = new JsonObject
                {
                    ["rate_hz"] = resample.RateHz,
                    ["quality"] = StepJson.Node(resample.Resampler.Quality),
                    ["phase"] = StepJson.Node(resample.Resampler.Phase),
                };
                break;
            case ConversionAction.Dithered dithered:
                kind = StepKind.Dither;
                parameters = new JsonObject
                {
                    ["bits"] = dithered.Bits,
                    ["dither"] = StepJson.Node(dithered.Dither),
                    ["noise_shaping"] = dithered.Dither is Dither.NoiseShaping,
                };
                break;
            case ConversionAction.Modulate modulate:
                kind = StepKind.Modulate;
                parameters = new JsonObject
                {
                    ["kind"] = StepJson.Node(modulate.Modulator.Kind),
                    ["filter"] = StepJson.Node(modulate.Modulator.Filter),
                    ["trellis"] = StepJson.Node(modulate.Modulator.Trellis),
                };
                break;
            default:
                throw new InvalidOperationException("unknown conversion action");
        }
        return new SignalStep(kind, parameters, [effect.Effect], [], output);
    }

    /// <summary>
    /// The steps of the profile stages that run effects
    /// </summary>
    /// <param name="dsp">The compiled profile</param>
    /// <param name="format">The format the stages compute in</param>
    /// <returns>The steps, in the order of the stages</returns>
    private static IEnumerable<SignalStep> ProfileSteps(CompiledChain dsp, StepFormat format)
    {
        foreach (Profiles.Stage stage in dsp.Stages)
        {
            if (stage.Effects.Count == 0)
                continue;

            StepKind kind;
            JsonObject parameters;
            switch (stage.Role)
            {
                case StageRole.Pad:
                    kind = StepKind.Pad;
                    parameters = new JsonObject { ["tail_samples"] = dsp.TailSamples };
                    break;
                case StageRole.Headroom headroom:
                    kind = StepKind.Headroom;
                    parameters = new JsonObject
                    {
                        ["gain_db"] = StepJson.Node(headroom.GainDb),
                        ["automatic"] = headroom.Automatic,
                    };
                    break;
                case StageRole.Align:
                    kind = StepKind.Align;
                    parameters = new JsonObject
                    {
                        ["delays"] = new JsonArray(stage.Effects[0].Skip(1).Select(delay => (JsonNode)delay).ToArray()),
                    };
                    break;
                case StageRole.Of elementRole:
                    kind = ElementKind(elementRole.Element);
                    parameters = ElementParameters(elementRole.Element, stage.Fir);
                    break;
                default:
                    throw new InvalidOperationException("unknown stage role");
            }
            yield return new SignalStep(kind, parameters, stage.Effects, [], format);
        }
    }

    /// <summary>
    /// What the step of a profile element does
    /// </summary>
    /// <param name="element">The element</param>
    /// <returns>The kind of its step</returns>
    private static StepKind ElementKind(Element element) => element switch
    {
        EqElement => StepKind.Equalizer,
        FirElement => StepKind.Fir,
        GainElement => StepKind.Gain,
        DelayElement => StepKind.Delay,
        CrossfeedElement => StepKind.Crossfeed,
        FirfitElement => StepKind.Firfit,
        BiquadElement => StepKind.Biquad,
        _ => throw new InvalidOperationException("unknown element"),
    };

    /// <summary>
    /// The fields of an element's type, its id and name, and the variant a FIR stage runs
    /// </summary>
    /// <param name="element">The element</param>
    /// <param name="fir">The variant a FIR stage runs</param>
    /// <returns>The parameters of its step</returns>
    private static JsonObject ElementParameters(Element element, FirStage? fir)
    {
        JsonObject parameters = StepJson.Node(element)!.AsObject();
        foreach (string field in s_envelopeFields)
            parameters.Remove(field);

        parameters["id"] = element.Id;
        parameters["name"] = element.Name;
        if (fir is not null)
        {
            parameters["impulse_name"] = fir.ImpulseName;
            parameters["taps"] = fir.Taps;
            parameters["variant_rate_hz"] = fir.SampleRateHz;
            parameters["peak_offset_samples"] = fir.PeakOffsetSamples;
            parameters["routes"] = fir.Routes.Count;
        }

        return parameters;
    }

    #endregion
}

/// <summary>
/// The JSON values of the step parameters, protocol types written as on the wire
/// </summary>
internal static class StepJson
{
    #region Public methods

    /// <summary>
    /// <paramref name="value"/> as a JSON node
    /// </summary>
    /// <typeparam name="T">The type of the value, known to the wire context</typeparam>
    /// <param name="value">The value</param>
    /// <returns>The node; <see langword="null"/> for a null value</returns>
    public static JsonNode? Node<T>(T value) =>
        JsonSerializer.SerializeToNode(value, (JsonTypeInfo<T>)EngineJsonContext.Wire.GetTypeInfo(typeof(T)));

    #endregion
}
