// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Impulses;
using LuxHPA.Common.BaseModels;

namespace LuxDsp.Engine.Profiles;

/// <summary>
/// The impulse a FIR element filters with, at the variant of the stage rate
/// </summary>
/// <param name="ImpulseName">The name of the impulse</param>
/// <param name="SampleRateHz">The rate of the variant</param>
/// <param name="PeakOffsetSamples">
/// Distance in samples of the main peak from the nominal centre that the SoX <c>fir</c> effect compensates,
/// measured on this variant
/// </param>
/// <param name="Taps">Taps per channel of the variant</param>
/// <param name="Routes">The stream paths it filters</param>
internal sealed record FirStage(string ImpulseName, uint SampleRateHz, long PeakOffsetSamples, uint Taps, IReadOnlyList<StreamRoute> Routes);

/// <summary>
/// One impulse file channel passed to <c>fir</c>: <paramref name="Effect"/> and <paramref name="Argument"/> locate
/// the argument that names it inside the stage
/// </summary>
/// <param name="Effect">The index of the <c>fir</c> effect in the stage</param>
/// <param name="Argument">The index of the argument in the effect</param>
/// <param name="Branch">The branch the file channel filters</param>
/// <param name="Sha256">The digest of the impulse file</param>
/// <param name="Path">The impulse file</param>
internal sealed record FirKernel(int Effect, int Argument, int Branch, string Sha256, string Path);

/// <summary>
/// The SoX effects of a FIR stage, its description and the kernels to bind
/// </summary>
/// <param name="Effects">The SoX effects with their arguments</param>
/// <param name="Stage">The description of the stage</param>
/// <param name="Kernels">The impulse file channels to bind</param>
internal sealed record CompiledFir(List<List<string>> Effects, FirStage Stage, List<FirKernel> Kernels);

/// <summary>
/// Compilation of a FIR element to the SoX <c>remix</c>/<c>delay</c>/<c>fir</c> effects that filter each channel
/// route with its own impulse channel
/// </summary>
internal static class FirBank
{
    #region Public methods

    /// <summary>
    /// The impulse exists and its routes fit a stream of <paramref name="channels"/> channels
    /// </summary>
    /// <param name="impulseId">The impulse</param>
    /// <param name="channels">The channels of the stream</param>
    /// <param name="resolver">The impulses the profile refers to</param>
    /// <exception cref="EngineError">The impulse is missing or does not fit</exception>
    public static void Validate(string impulseId, ushort channels, ImpulseResolver resolver)
    {
        ResolvedImpulse impulse = resolver.Resolve(impulseId);
        StreamRoutes(impulse, channels);
    }

    /// <summary>
    /// Compiles the FIR element for a stage at <paramref name="rate"/> with <paramref name="channels"/> channels
    /// </summary>
    /// <param name="impulseId">The impulse</param>
    /// <param name="rate">The rate of the stage</param>
    /// <param name="channels">The channels of the stream</param>
    /// <param name="resolver">The impulses the profile refers to</param>
    /// <returns>The SoX effects of the stage, its description and the kernels to bind</returns>
    /// <remarks>
    /// Routes that keep every channel on itself filter the channels in place, each with its file channel. Otherwise
    /// each route gets its own branch: <c>remix</c> splits the inputs, <c>fir</c> filters every branch with its file
    /// channel and a second <c>remix</c> sums the branches of each output. Outputs that no route reaches pass
    /// through unchanged. A peak before the nominal centre would make <c>fir</c> drop the beginning of the signal:
    /// the filtered branches are delayed by that distance first, so the stage adds no latency.
    /// </remarks>
    /// <exception cref="EngineError">The impulse has no variant at the rate, or does not fit</exception>
    public static CompiledFir Compile(string impulseId, uint rate, ushort channels, ImpulseResolver resolver)
    {
        ResolvedImpulse impulse = resolver.Resolve(impulseId);
        if (!impulse.Variants.TryGetValue(rate, out ResolvedVariant? variant))
            throw EngineError.Unprocessable("fir_variant_missing", new ErrorParameter("impulse", impulse.Name), new ErrorParameter("rate", rate));

        List<StreamRoute> routes = StreamRoutes(impulse, channels)
            .OrderBy(route => route.OutputChannel)
            .ThenBy(route => route.InputChannel)
            .ToList();

        // A bank whose routes keep each channel on itself filters the channels in place: `fir` with no `remix` around
        // it stays on the Vulkan device. Otherwise each route is a branch of its own.
        bool diagonal = routes.All(route => route.InputChannel == route.OutputChannel);
        List<List<string>> effects = [];
        List<List<string>> outputs = Enumerable.Range(0, channels).Select(_ => new List<string>()).ToList();
        int branches = channels;
        if (!diagonal)
        {
            List<string> split = ["remix", "-m"];
            for (int index = 0; index < routes.Count; index++)
            {
                split.Add(routes[index].InputChannel.ToString());
                outputs[routes[index].OutputChannel - 1].Add((index + 1).ToString());
            }

            branches = routes.Count;
            for (int index = 0; index < outputs.Count; index++)
            {
                if (outputs[index].Count != 0)
                    continue;

                split.Add((index + 1).ToString());

                // The SoX channel bank gives unfiltered branches a unit response and aligns its origin with the
                // filtered ones
                branches++;
                outputs[index].Add(branches.ToString());
            }

            effects.Add(split);
        }

        // The branch of each route: its channel in place, its own branch otherwise
        List<int> routeBranches = routes.Select((route, index) => diagonal ? route.OutputChannel : index + 1).ToList();
        if (variant.PeakOffsetSamples < 0)
        {
            string lead = $"{-variant.PeakOffsetSamples}s";
            List<string> delay = ["delay"];
            delay.AddRange(Enumerable.Range(1, branches).Select(branch => routeBranches.Contains(branch) ? lead : "0s"));
            effects.Add(delay);
        }

        List<string> fir = ["fir"];
        List<FirKernel> kernels = new List<FirKernel>(routes.Count);
        for (int index = 0; index < routes.Count; index++)
        {
            string path = variant.Paths.ElementAtOrDefault(routes[index].FileChannel - 1) ?? throw EngineError.Internal();
            kernels.Add(new FirKernel(effects.Count, fir.Count, routeBranches[index], variant.Sha256, path));
            fir.Add($"{routeBranches[index]}=impulse:{impulse.Id}@{rate}#{routes[index].FileChannel}");
        }

        effects.Add(fir);
        if (!diagonal)
        {
            List<string> sum = ["remix", "-m"];
            sum.AddRange(outputs.Select(branchList => string.Join(',', branchList)));
            effects.Add(sum);
        }

        return new CompiledFir(effects, new FirStage(impulse.Name, rate, variant.PeakOffsetSamples, variant.Taps, routes), kernels);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The stream paths of <paramref name="impulse"/> on a stream of <paramref name="channels"/> channels
    /// </summary>
    /// <param name="impulse">The impulse</param>
    /// <param name="channels">The channels of the stream</param>
    /// <returns>The stream paths</returns>
    /// <exception cref="EngineError">The channel map does not fit the stream</exception>
    private static List<StreamRoute> StreamRoutes(ResolvedImpulse impulse, ushort channels)
    {
        try
        {
            return ImpulseLibrary.StreamRoutes(impulse.ChannelMap, channels);
        }
        catch (ArgumentException)
        {
            throw ProfileDocument.Invalid("fir_channels", new ErrorParameter("impulse", impulse.Name), new ErrorParameter("channels", channels));
        }
    }

    #endregion
}
