// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Impulses;
using LuxHPA.Common.BaseModels;
using System.Globalization;

namespace LuxDsp.Engine.Profiles;

/// <summary>
/// The chain at one working rate and channel count
/// </summary>
/// <param name="RateHz">The working rate</param>
/// <param name="Channels">The channels of the stream</param>
/// <param name="Stages">The stages, in signal order</param>
/// <param name="LatencySamples">
/// Delay common to every channel at the end of the chain, in samples at <see cref="RateHz"/>: the FIR peaks past
/// their nominal centre. Delay elements are part of the sound and do not count.
/// </param>
/// <param name="TailSamples">
/// Silence the chain appends to every stream, in samples at <see cref="RateHz"/>: the latency and the taps of each
/// FIR past its centre, which the SoX <c>fir</c> effect lets out only on input past the end
/// </param>
/// <param name="AutoHeadroom">
/// The headroom is computed from the response of the chain once its impulse files are bound, see
/// <see cref="AddHeadroom"/>
/// </param>
internal sealed record CompiledChain(
    uint RateHz,
    ushort Channels,
    List<Stage> Stages,
    ulong LatencySamples,
    ulong TailSamples,
    bool AutoHeadroom)
{
    #region Public methods

    /// <summary>
    /// Every effect of every stage, flattened into one SoX argument list
    /// </summary>
    /// <returns>The SoX arguments</returns>
    public List<string> EffectArgs() => this.Stages.SelectMany(stage => stage.Effects.SelectMany(effect => effect)).ToList();

    /// <summary>
    /// Samples the FIR stages need to reach their steady state
    /// </summary>
    /// <returns>The taps of every stage, summed</returns>
    public ulong SettlingSamples()
    {
        ulong samples = 0;
        foreach (Stage stage in this.Stages)
        {
            samples += stage.Taps;
        }

        return samples;
    }

    /// <summary>
    /// Whether no stage has an effect
    /// </summary>
    /// <returns>Whether the chain has no effect</returns>
    public bool IsEmpty() => this.Stages.All(stage => stage.Effects.Count == 0);

    /// <summary>
    /// Puts the headroom gain at the start of the chain, after the padding; a gain of 0 dB adds nothing
    /// </summary>
    /// <param name="gainDb">The gain</param>
    /// <param name="automatic">Whether the gain is computed</param>
    public void AddHeadroom(double gainDb, bool automatic)
    {
        if (gainDb == 0.0)
            return;

        int index = this.Stages.FirstOrDefault()?.Role is StageRole.Pad ? 1 : 0;
        this.Stages.Insert(index, new Stage(null, new StageRole.Headroom(gainDb, automatic), [["gain", Compiler.Number(gainDb)]]));
    }

    #endregion
}

/// <summary>
/// One element of the document, in document order, or a stage of the chain itself (<paramref name="ElementId"/> is
/// <see langword="null"/>): the padding of the tail, the headroom, and the alignments of the channels. A bypassed
/// element has no effects.
/// </summary>
/// <param name="ElementId">The element, <see langword="null"/> for a stage of the chain itself</param>
/// <param name="Role">What the stage does</param>
/// <param name="Effects">
/// Each entry is one SoX effect: its name followed by its arguments. FIR files appear as
/// <c>impulse:&lt;id&gt;@&lt;rate&gt;#&lt;channel&gt;</c> until preparation.
/// </param>
internal sealed record Stage(string? ElementId, StageRole Role, List<List<string>> Effects)
{
    /// <summary>
    /// The FIR the stage filters with, <see langword="null"/> for a stage without one
    /// </summary>
    public FirStage? Fir { get; init; }

    /// <summary>
    /// Taps of the FIR the stage filters with; 0 without one
    /// </summary>
    public uint Taps { get; init; }

    /// <summary>
    /// The impulse file channels the stage binds to its <c>fir</c> arguments
    /// </summary>
    public List<FirKernel> Kernels { get; init; } = [];
}

/// <summary>
/// What a stage does in the chain, for the signal path
/// </summary>
internal abstract record StageRole
{
    /// <summary>
    /// Trailing silence that lets the FIR delay out
    /// </summary>
    public sealed record Pad : StageRole;

    /// <summary>
    /// The gain at the start of the chain, set by hand or computed
    /// </summary>
    /// <param name="GainDb">The gain</param>
    /// <param name="Automatic">Whether the gain is computed</param>
    public sealed record Headroom(double GainDb, bool Automatic) : StageRole;

    /// <summary>
    /// Delay of the leading channels up to the slowest one
    /// </summary>
    public sealed record Align : StageRole;

    /// <summary>
    /// An element of the document
    /// </summary>
    /// <param name="Element">The element</param>
    public sealed record Of(Element Element) : StageRole;
}

/// <summary>
/// Compilation of a profile document to the effects of the SoX fork, shared by the response analysis and by
/// playback
/// </summary>
internal static class Compiler
{
    #region Constants

    /// <summary>
    /// Taps of the FIR that the sox_ng2 <c>firfit</c> effect designs at every rate
    /// </summary>
    private const uint FirfitTaps = 2047;

    #endregion

    #region Public methods

    /// <summary>
    /// Saving checks that do not depend on the working rate: every referenced impulse exists and its routes fit
    /// the stream
    /// </summary>
    /// <param name="document">The document</param>
    /// <param name="channels">The channels of the stream</param>
    /// <param name="resolver">The impulses the FIR elements filter with</param>
    /// <exception cref="EngineError">An impulse is missing or does not fit</exception>
    public static void ValidateImpulses(ProfileDocument document, ushort channels, ImpulseResolver resolver)
    {
        foreach (string id in ImpulseIds(document))
        {
            FirBank.Validate(id, channels, resolver);
        }
    }

    /// <summary>
    /// Impulses the document refers to, bypassed elements included, in ordinal order
    /// </summary>
    /// <param name="document">The document</param>
    /// <returns>The impulse ids</returns>
    public static List<string> ImpulseIds(ProfileDocument document) =>
        document.Elements.OfType<FirElement>()
            .Select(element => element.ImpulseId)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Names of the active impulses with no variant at <paramref name="rate"/>, in ordinal order
    /// </summary>
    /// <param name="document">The document</param>
    /// <param name="rate">The working rate</param>
    /// <param name="resolver">The impulses the FIR elements filter with</param>
    /// <returns>The impulse names</returns>
    public static List<string> MissingVariants(ProfileDocument document, uint rate, ImpulseResolver resolver) =>
        document.Elements.OfType<FirElement>()
            .Where(element => !element.Bypass)
            .Select(element => resolver.Entries.GetValueOrDefault(element.ImpulseId))
            .OfType<ResolvedImpulse>()
            .Where(impulse => !impulse.Variants.ContainsKey(rate))
            .Select(impulse => impulse.Name)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Compiles the document for a stream at <paramref name="rate"/> Hz with <paramref name="channels"/> channels
    /// </summary>
    /// <param name="document">The document</param>
    /// <param name="rate">The working rate</param>
    /// <param name="channels">The channels of the stream</param>
    /// <param name="resolver">The impulses the FIR elements filter with</param>
    /// <returns>The chain</returns>
    /// <exception cref="EngineError">The document cannot be compiled for that stream</exception>
    public static CompiledChain Compile(ProfileDocument document, uint rate, ushort channels, ImpulseResolver resolver)
    {
        if (!ProfileDocument.ValidPcmRate(rate))
            throw ProfileDocument.Invalid("working_rate", new ErrorParameter("rate", rate));

        List<Stage> stages = new List<Stage>(document.Elements.Count + 2);

        // Delay of each channel accumulated by the FIR stages, in samples
        ulong[] lags = new ulong[channels];

        // Taps of the FIR stages past their centre, in samples
        ulong drain = 0;
        foreach (Element element in document.Elements)
        {
            Stage stage = new Stage(element.Id, new StageRole.Of(element), []);
            if (!element.Bypass)
                stage = CompileElement(element, stage, rate, channels, resolver, stages, lags);
            drain += stage.Taps >> 1;
            stages.Add(stage);
        }

        AddAlignment(stages, lags);
        ulong latency = lags.FirstOrDefault();
        ulong tail = latency + drain;
        if (tail > 0)
        {
            // The FIR stages end the stream as long as it came in: silence past the end lets the delayed and ringing
            // tail out
            stages.Insert(0, new Stage(null, new StageRole.Pad(), [["pad", "0", $"{tail}s"]]));
        }

        CompiledChain chain = new CompiledChain(rate, channels, stages, latency, tail, document.AutoHeadroom);
        if (!document.AutoHeadroom)
            chain.AddHeadroom(document.HeadroomDb, false);

        return chain;
    }

    /// <summary>
    /// Formats an effect argument with at most nine decimals and no trailing zeros
    /// </summary>
    /// <param name="value">The value</param>
    /// <returns>The argument</returns>
    public static string Number(double value)
    {
        string trimmed = value.ToString("F9", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
        return trimmed == "-0" ? "0" : trimmed;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The stage of an active element: its effects, and its FIR when it filters with one. A FIR that mixes the
    /// channels and a crossfeed first align the channels with a stage added to <paramref name="stages"/>.
    /// </summary>
    /// <param name="element">The element</param>
    /// <param name="stage">The stage of the element, without effects</param>
    /// <param name="rate">The working rate</param>
    /// <param name="channels">The channels of the stream</param>
    /// <param name="resolver">The impulses the FIR elements filter with</param>
    /// <param name="stages">The stages compiled so far</param>
    /// <param name="lags">Delay of each channel accumulated by the FIR stages, in samples</param>
    /// <returns>The stage with its effects</returns>
    /// <exception cref="EngineError">The element cannot be compiled for that stream</exception>
    private static Stage CompileElement(
        Element element,
        Stage stage,
        uint rate,
        ushort channels,
        ImpulseResolver resolver,
        List<Stage> stages,
        ulong[] lags)
    {
        switch (element)
        {
            case EqElement eq:
                // The biquads of the fork exist only below Nyquist: a band at or above it is left out of the chain
                if (eq.FrequencyHz < rate / 2.0)
                    stage.Effects.Add(EqEffect(eq, channels));
                return stage;
            case FirElement fir:
                return CompileFir(fir, stage, rate, channels, resolver, stages, lags);
            case FirfitElement firfit:
            {
                // A linear-phase FIR whose delay `firfit` compensates, as `fir` does
                List<string> effect = ["firfit"];
                foreach (FirfitKnot knot in firfit.Knots)
                {
                    effect.Add(Number(knot.FrequencyHz));
                    effect.Add(Number(knot.GainDb));
                }

                return stage with { Effects = [effect], Taps = FirfitTaps };
            }
            case BiquadElement biquad:
            {
                List<string> effect = ["biquad"];
                IReadOnlyList<ushort> selected = biquad.Channels.Resolve(channels);
                if (selected.Count != channels)
                    effect.Add($"--channels={string.Join(',', selected)}");

                double[] coefficients = [biquad.B0, biquad.B1, biquad.B2, biquad.A0, biquad.A1, biquad.A2];
                effect.AddRange(coefficients.Select(coefficient => coefficient.ToString("R", CultureInfo.InvariantCulture)));
                stage.Effects.Add(effect);
                return stage;
            }
            case GainElement gain:
            {
                // `gain` on every channel; on part of them, a `remix` that scales the selected channels by the gain
                // in dB and passes the others
                IReadOnlyList<ushort> selected = gain.Channels.Resolve(channels);
                if (selected.Count == channels)
                {
                    stage.Effects.Add(["gain", Number(gain.GainDb)]);
                }
                else
                {
                    List<string> effect = ["remix", "-m"];
                    effect.AddRange(Enumerable.Range(1, channels).Select(channel =>
                        selected.Contains((ushort)channel) ? $"{channel}p{Number(gain.GainDb)}" : channel.ToString()));
                    stage.Effects.Add(effect);
                }

                return stage;
            }
            case DelayElement delay:
            {
                // `delay` takes one position per channel; unselected channels get zero
                IReadOnlyList<ushort> selected = delay.Channels.Resolve(channels);
                string seconds = Number(delay.DelayMs / 1_000.0);
                List<string> effect = ["delay"];
                effect.AddRange(Enumerable.Range(1, channels).Select(channel => selected.Contains((ushort)channel) ? seconds : "0"));
                stage.Effects.Add(effect);
                return stage;
            }
            case CrossfeedElement crossfeed:
                if (channels != 2)
                    throw ProfileDocument.Invalid("crossfeed_needs_stereo", new ErrorParameter("element", crossfeed.Id));

                // It mixes the channels and adds no delay of its own
                AddAlignment(stages, lags);
                stage.Effects.Add(["crossfeed", Number(crossfeed.CutoffHz), Number(crossfeed.FeedDb)]);
                return stage;
            default:
                return stage;
        }
    }

    /// <summary>
    /// The biquad of an equalizer band below Nyquist
    /// </summary>
    /// <param name="eq">The band</param>
    /// <param name="channels">The channels of the stream</param>
    /// <returns>The effect with its arguments</returns>
    /// <exception cref="EngineError">The band is on part of the channels of a stream that is not stereo</exception>
    private static List<string> EqEffect(EqElement eq, ushort channels)
    {
        string frequency = Number(eq.FrequencyHz);
        string width = $"{Number(eq.Q)}q";
        string gain = Number(eq.GainDb ?? 0.0);
        List<string> effect;
        switch (eq.Shape)
        {
            case EqShape.Peak:
                effect = ["equalizer", frequency, width, gain];
                break;
            case EqShape.LowShelf:
                effect = ["bass", gain, frequency, width];
                break;
            case EqShape.HighShelf:
                effect = ["treble", gain, frequency, width];
                break;
            case EqShape.LowPass:
                effect = ["lowpass", "-2", frequency, width];
                break;
            case EqShape.HighPass:
                effect = ["highpass", "-2", frequency, width];
                break;
            case EqShape.Notch:
                effect = ["bandreject", frequency, width];
                break;
            default:
                effect = ["allpass", frequency, width];
                break;
        }

        // `--channels=N` filters channel N and passes the other one. The chains are stereo, so a band on part of the
        // channels is a band on one channel.
        IReadOnlyList<ushort> selected = eq.Channels.Resolve(channels);
        if (selected.Count != channels)
        {
            if (channels != 2)
                throw ProfileDocument.Invalid("partial_eq_needs_stereo", new ErrorParameter("element", eq.Id));

            effect.Insert(1, $"--channels={selected[0]}");
        }

        return effect;
    }

    /// <summary>
    /// The stage of a FIR element, and the delay its peak adds to the outputs it reaches. A bank that mixes the
    /// channels first aligns them with a stage added to <paramref name="stages"/>.
    /// </summary>
    /// <param name="fir">The element</param>
    /// <param name="stage">The stage of the element, without effects</param>
    /// <param name="rate">The working rate</param>
    /// <param name="channels">The channels of the stream</param>
    /// <param name="resolver">The impulses the FIR elements filter with</param>
    /// <param name="stages">The stages compiled so far</param>
    /// <param name="lags">Delay of each channel accumulated by the FIR stages, in samples</param>
    /// <returns>The stage with the effects and the kernels of the bank</returns>
    /// <exception cref="EngineError">The impulse has no variant at the rate, or does not fit</exception>
    private static Stage CompileFir(
        FirElement fir,
        Stage stage,
        uint rate,
        ushort channels,
        ImpulseResolver resolver,
        List<Stage> stages,
        ulong[] lags)
    {
        CompiledFir compiled = FirBank.Compile(fir.ImpulseId, rate, channels, resolver);
        IReadOnlyList<StreamRoute> routes = compiled.Stage.Routes;
        if (routes.Any(route => route.InputChannel != route.OutputChannel))
            AddAlignment(stages, lags);

        // The inputs of a route are aligned with its output: a late peak delays every output the impulse reaches. An
        // early one adds nothing: the FIR bank delays the filtered branches by its lead.
        ulong added = (ulong)Math.Max(compiled.Stage.PeakOffsetSamples, 0);
        foreach (ushort output in routes.Select(route => route.OutputChannel).Distinct())
        {
            lags[output - 1] += added;
        }

        return stage with
        {
            Effects = compiled.Effects,
            Fir = compiled.Stage,
            Taps = compiled.Stage.Taps,
            Kernels = compiled.Kernels,
        };
    }

    /// <summary>
    /// Delays every channel to the latest one, if they differ
    /// </summary>
    /// <param name="stages">The stages compiled so far, which the alignment is appended to</param>
    /// <param name="lags">Delay of each channel accumulated by the FIR stages, in samples; on return, the latest one for every channel</param>
    private static void AddAlignment(List<Stage> stages, ulong[] lags)
    {
        if (lags.Length == 0)
            return;

        ulong latest = lags.Max();
        if (lags.All(lag => lag == latest))
            return;

        List<string> effect = ["delay"];
        effect.AddRange(lags.Select(lag => $"{latest - lag}s"));
        Array.Fill(lags, latest);
        stages.Add(new Stage(null, new StageRole.Align(), [effect]));
    }

    #endregion
}
