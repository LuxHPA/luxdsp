// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Pipeline;
using LuxHPA.Common;
using LuxHPA.Common.Converters;
using LuxHPA.Protocol.Messages;
using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LuxDsp.Engine.Profiles;

/// <summary>
/// A stored profile with the impulses it refers to
/// </summary>
/// <param name="Document">The profile</param>
/// <param name="Resolver">The impulses of its FIR elements</param>
internal sealed record LoadedProfile(ProfileDocument Document, ImpulseResolver Resolver)
{
    #region Public methods

    /// <summary>
    /// One issue for each active impulse without a variant at one of <paramref name="rates"/>
    /// </summary>
    /// <param name="rates">The working rates</param>
    /// <returns>The issues; empty when every active impulse has a variant at every rate</returns>
    public List<Issue> MissingVariants(IEnumerable<uint> rates)
    {
        List<Issue> issues = new List<Issue>();
        foreach (uint rate in rates)
        {
            foreach (string impulse in Compiler.MissingVariants(this.Document, rate, this.Resolver))
            {
                issues.Add(Issue.MissingVariant(impulse, rate));
            }
        }

        return issues;
    }

    #endregion
}

/// <summary>
/// A conversion effect with what it does
/// </summary>
/// <param name="Action">What the effect does, for the signal path</param>
/// <param name="Effect">The SoX effect: its name followed by its arguments</param>
internal sealed record ConversionEffect(ConversionAction Action, List<string> Effect);

/// <summary>
/// What a conversion effect does, for the signal path
/// </summary>
internal abstract record ConversionAction
{
    /// <summary>
    /// Rate conversion to <paramref name="RateHz"/>
    /// </summary>
    /// <param name="RateHz">The rate reached</param>
    /// <param name="Resampler">The filter settings</param>
    public sealed record Resample(uint RateHz, Resampler Resampler) : ConversionAction;

    /// <summary>
    /// Dither to <paramref name="Bits"/>
    /// </summary>
    /// <param name="Bits">The output depth</param>
    /// <param name="Dither">The dither</param>
    public sealed record Dithered(ushort Bits, Dither Dither) : ConversionAction;

    /// <summary>
    /// The modulator that produces the DSD output
    /// </summary>
    /// <param name="Modulator">Its settings</param>
    public sealed record Modulate(Modulator Modulator) : ConversionAction;
}

/// <summary>
/// The whole SoX chain a player runs for one source: the conversion of the player decides the output and the working
/// rate, the profile runs at the working rate and one quantization closes the chain
/// </summary>
internal sealed class RuntimeChain
{
    #region Constants

    /// <summary>
    /// The gain the SoX <c>rate</c> effect leaves for the overshoot of its own filter, 1/(2/sinc(π/3)-1): an
    /// automatic headroom keeps the same margin when the chain converts the rate
    /// </summary>
    private const double ResamplerGain = 0.705;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the chain
    /// </summary>
    /// <param name="output">The format the player receives</param>
    /// <param name="nativeDsd">The DSD bitstream reaches the player untouched</param>
    /// <param name="before">Conversion to the working rate</param>
    /// <param name="dsp">The profile at the working rate, when one applies</param>
    /// <param name="after">The final quantization</param>
    /// <param name="opusBitrateKbps">The bit rate of the Opus encoder that writes the output, when the output is Opus</param>
    /// <param name="impulseRefs">Ids of the impulses the profile refers to</param>
    private RuntimeChain(
        AudioFormat output,
        bool nativeDsd,
        List<ConversionEffect> before,
        CompiledChain? dsp,
        List<ConversionEffect> after,
        uint? opusBitrateKbps,
        List<string> impulseRefs)
    {
        this.Output = output;
        this.NativeDsd = nativeDsd;
        this.Before = before;
        this.Dsp = dsp;
        this.After = after;
        this.OpusBitrateKbps = opusBitrateKbps;
        this.ImpulseRefs = impulseRefs;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Builds the chain for <paramref name="source"/> from the player conversion and profile. <paramref name="backend"/>
    /// is where the chain runs.
    /// </summary>
    /// <param name="profile">The profile of the player; <see langword="null"/> when it has none</param>
    /// <param name="conversion">The conversion of the player</param>
    /// <param name="source">The source</param>
    /// <param name="capabilities">The capabilities of the player</param>
    /// <param name="backend">Where the chain runs</param>
    /// <returns>The chain</returns>
    /// <exception cref="ConversionRefusal">
    /// The capabilities no longer allow the conversion, or the conversion cannot play the source
    /// </exception>
    /// <exception cref="InvalidOperationException">The profile cannot be compiled at the working rate</exception>
    public static RuntimeChain Resolve(
        LoadedProfile? profile,
        PlayerConversion conversion,
        Source source,
        Capabilities capabilities,
        ChainBackend backend)
    {
        List<Issue> issues = Conversions.Validate(conversion, capabilities, backend);
        if (issues.Count > 0)
            throw new ConversionRefusal(issues);

        if (conversion.BitPerfect)
            profile = null;

        AttachedProfile attached;
        if (profile is null)
        {
            attached = AttachedProfile.None;
        }
        else if (profile.Document.HasEffects())
        {
            attached = AttachedProfile.WithEffects;
        }
        else
        {
            attached = AttachedProfile.WithoutEffects;
        }
        DecisionOutcome outcome = Conversions.Decide(conversion, capabilities, source, attached, backend);
        if (outcome.Decision is not Decision decision)
            throw ConversionRefusal.One(outcome.Issue!);

        List<ConversionEffect> before = new List<ConversionEffect>();
        CompiledChain? dsp = null;
        List<ConversionEffect> after = new List<ConversionEffect>();
        uint? opusBitrateKbps = null;
        if (decision.Processing is Processing.Converted converted)
        {
            uint working = converted.WorkingRateHz;
            Resampler resampler = converted.Resampler;
            if (profile is not null)
                dsp = CompileProfile(profile, working);

            ushort? sourceBits;
            if (source is Source.Pcm pcm)
            {
                if (pcm.SampleRateHz != working)
                    before.Add(Resample(resampler, working));

                sourceBits = pcm.Bits;
            }
            else
            {
                // The SoX fork reads DSD at its bit rate; the first stage brings it to PCM
                before.Add(Resample(resampler, Conversions.DsdWorkingRateHz));
                if (working != Conversions.DsdWorkingRateHz)
                    before.Add(Resample(resampler, working));

                sourceBits = 1;
            }

            switch (converted.Quantizer)
            {
                case Quantizer.Dithered dithered:
                    // Samples that nothing changed and that already fit the output depth pass without dither
                    bool processed = before.Count > 0 || dsp?.IsEmpty() == false;
                    if ((processed || !sourceBits.HasValue || sourceBits.Value > dithered.Bits)
                        && dithered.Dither.Effect(dithered.Bits) is List<string> effect)
                    {
                        after.Add(new ConversionEffect(new ConversionAction.Dithered(dithered.Bits, dithered.Dither), effect));
                    }

                    break;
                case Quantizer.Sdm sdm:
                    if (working != sdm.RateHz)
                        after.Add(Resample(resampler, sdm.RateHz));

                    after.Add(new ConversionEffect(new ConversionAction.Modulate(sdm.Modulator), sdm.Modulator.Effect()));
                    break;
                case Quantizer.Opus opus:
                    opusBitrateKbps = opus.BitrateKbps;
                    break;
            }
        }

        RuntimeChain chain = new RuntimeChain(
            decision.Output,
            source is Source.Dsd && decision.Output is AudioFormat.Dsd && decision.Processing is Processing.Untouched,
            before,
            dsp,
            after,
            opusBitrateKbps,
            profile is null ? [] : Compiler.ImpulseIds(profile.Document));

        // The source is left out: the output, the effects and the bit rate of an Opus encoder tell whether a track of
        // another depth can follow in the same chain
        string encoder = opusBitrateKbps is uint kbps ? $"\nopus {kbps}" : string.Empty;
        chain.Identity = Support.Sha256Hex($"runtime-chain\n{FormatJson(chain.Output)}\n{string.Join(' ', chain.EffectArgs())}{encoder}");
        return chain;
    }

    /// <summary>
    /// Checks that the SoX of the chains runs every effect of the profile, binds the impulse files, adds an automatic
    /// headroom, analysed on the CPU engine, and seals the identity with that engine and the contents of the files.
    /// <paramref name="cancellation"/> stops the headroom analysis.
    /// </summary>
    /// <param name="playback">The engines the player plays with</param>
    /// <param name="library">The impulses the profile refers to</param>
    /// <param name="analyzer">The analyzer of the headroom</param>
    /// <param name="cancellation">Stops the headroom analysis</param>
    /// <exception cref="ConversionRefusal">The SoX of the chains lacks an effect of the profile</exception>
    /// <exception cref="InvalidOperationException">
    /// The CPU engine failed its verification, an impulse file is invalid or the headroom cannot be computed
    /// </exception>
    public async Task PrepareAsync(PlaybackEngines playback, ImpulseLibrary library, ResponseAnalyzer analyzer, CancellationToken cancellation)
    {
        string fingerprint = playback.Sox.Fingerprint;
        foreach (Stage stage in this.Dsp?.Stages ?? [])
        {
            foreach (List<string> effect in stage.Effects)
            {
                if (playback.Lacks(effect[0]))
                    throw ConversionRefusal.One(Issue.MissingEffect(effect[0]));
            }
        }

        bool resamples = this.Before.Concat(this.After).Any(effect => effect.Action is ConversionAction.Resample);
        double? headroom = null;
        List<string> digests = [];
        if (this.Dsp is not null)
        {
            digests = Preparation.BindImpulseFiles(library.Storage, this.Dsp);
            if (this.Dsp.AutoHeadroom)
            {
                double marginDb = resamples ? -20.0 * Math.Log10(ResamplerGain) : 0.0;
                try
                {
                    headroom = await Preparation.AddAutoHeadroomAsync(analyzer, this.Dsp, digests, fingerprint, marginDb, cancellation);
                }
                catch (InvalidOperationException error)
                {
                    throw new InvalidOperationException($"automatic headroom failed: {error.Message}", error);
                }
            }
        }

        string bound = string.Join(", ", digests.Select(digest => $"\"{digest}\""));
        string added = headroom.HasValue ? $"Some({headroom.Value.ToString("R", CultureInfo.InvariantCulture)})" : "None";
        this.Identity = Support.Sha256Hex($"{this.Identity}\n{fingerprint}\n[{bound}]\n{added}");
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The JSON of <paramref name="format"/> as the player protocol writes it, with its fields in wire order
    /// </summary>
    /// <param name="format">The format</param>
    /// <returns>The JSON</returns>
    private static string FormatJson(AudioFormat format)
    {
        ArrayBufferWriter<byte> buffer = new ArrayBufferWriter<byte>(256);
        using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            switch (format)
            {
                case AudioFormat.Pcm pcm:
                    writer.WriteString("format", "pcm");
                    writer.WriteString("sample_type", SnakeCaseEnumConverter<PcmSampleType>.Name(pcm.SampleType));
                    writer.WriteNumber("valid_bits", pcm.ValidBits);
                    writer.WriteNumber("slot_bits", pcm.SlotBits);
                    writer.WriteString("endianness", SnakeCaseEnumConverter<Endianness>.Name(pcm.Endianness));
                    writer.WriteNumber("sample_rate_hz", pcm.SampleRateHz);
                    writer.WriteNumber("channels", pcm.Channels);
                    break;
                case AudioFormat.Dsd dsd:
                    writer.WriteString("format", "dsd");
                    writer.WriteString("packing", SnakeCaseEnumConverter<DsdPacking>.Name(dsd.Packing));
                    writer.WriteString("layout", SnakeCaseEnumConverter<DsdLayout>.Name(dsd.Layout));
                    writer.WriteNumber("bit_rate_hz", dsd.BitRateHz);
                    writer.WriteNumber("channels", dsd.Channels);
                    writer.WriteString("bit_order", SnakeCaseEnumConverter<DsdBitOrder>.Name(dsd.BitOrder));
                    break;
                case AudioFormat.Opus opus:
                    writer.WriteString("format", "opus");
                    writer.WriteNumber("sample_rate_hz", opus.SampleRateHz);
                    writer.WriteNumber("channels", opus.Channels);
                    break;
                default:
                    throw new InvalidOperationException("unknown audio format");
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// The SoX effect arguments of the whole chain, in order
    /// </summary>
    /// <returns>The SoX arguments</returns>
    private List<string> EffectArgs()
    {
        List<string> args = new List<string>();
        foreach (ConversionEffect effect in this.Before)
        {
            args.AddRange(effect.Effect);
        }

        if (this.Dsp is not null)
            args.AddRange(this.Dsp.EffectArgs());

        foreach (ConversionEffect effect in this.After)
        {
            args.AddRange(effect.Effect);
        }

        return args;
    }

    /// <summary>
    /// The profile compiled at the working rate
    /// </summary>
    /// <param name="profile">The profile</param>
    /// <param name="working">The working rate</param>
    /// <returns>The compiled chain</returns>
    /// <exception cref="ConversionRefusal">An active impulse has no variant at the working rate</exception>
    /// <exception cref="InvalidOperationException">The profile cannot be compiled at the working rate</exception>
    private static CompiledChain CompileProfile(LoadedProfile profile, uint working)
    {
        List<Issue> missing = profile.MissingVariants([working]);
        if (missing.Count > 0)
            throw new ConversionRefusal(missing);

        try
        {
            return Compiler.Compile(profile.Document, working, PipelineFormat.OutputChannels, profile.Resolver);
        }
        catch (EngineError error)
        {
            throw new InvalidOperationException($"profile compilation failed: {error.Message}", error);
        }
    }

    /// <summary>
    /// The rate conversion to <paramref name="rateHz"/>
    /// </summary>
    /// <param name="resampler">The resampler</param>
    /// <param name="rateHz">The target rate</param>
    /// <returns>The effect</returns>
    private static ConversionEffect Resample(Resampler resampler, uint rateHz) =>
        new ConversionEffect(new ConversionAction.Resample(rateHz, resampler), resampler.Effect(rateHz));

    #endregion

    #region Properties

    /// <summary>
    /// The format the player receives
    /// </summary>
    public AudioFormat Output { get; }

    /// <summary>
    /// The DSD bitstream reaches the player untouched
    /// </summary>
    public bool NativeDsd { get; }

    /// <summary>
    /// Conversion to the working rate
    /// </summary>
    public List<ConversionEffect> Before { get; }

    /// <summary>
    /// The profile at the working rate, when one applies
    /// </summary>
    public CompiledChain? Dsp { get; }

    /// <summary>
    /// The final quantization: dither, or the modulator, after a rate conversion when the working rate is not the
    /// DSD rate
    /// </summary>
    public List<ConversionEffect> After { get; }

    /// <summary>
    /// The bit rate of the Opus encoder that writes the output, when the output is Opus
    /// </summary>
    public uint? OpusBitrateKbps { get; }

    /// <summary>
    /// Ids of the impulses the profile refers to
    /// </summary>
    public List<string> ImpulseRefs { get; }

    /// <summary>
    /// Identity of the chain; preparation adds the engine and the files
    /// </summary>
    public string Identity { get; private set; } = "";

    #endregion
}
