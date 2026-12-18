// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Common.BaseModels;
using System.Runtime.CompilerServices;

namespace LuxDsp.Engine.Impulses;

/// <summary>
/// Variants at the reference rates, resampled from the closest uploaded variant
/// </summary>
internal static class VariantGeneration
{
    #region Constants

    /// <summary>
    /// Stop-band attenuation of the Kaiser design. In the double arithmetic of the generation the variants
    /// measure some 283 dB of stop band and a pass-band error below -287 dB, beyond the 276.9 dB, 46 bits, that SoX
    /// designs for <c>rate -x</c>.
    /// </summary>
    private const double AttenuationDb = 310.0;

    /// <summary>
    /// Transition band, in cycles per sample of the lower rate: from 98.2 % of Nyquist to Nyquist, where the
    /// stop band starts, so nothing aliases
    /// </summary>
    private const double TransitionCycles = 0.0089;

    #endregion

    #region Static fields

    /// <summary>
    /// Rates at which the library offers to generate missing variants
    /// </summary>
    public static readonly uint[] ReferenceRates =
        [44_100, 48_000, 88_200, 96_000, 176_400, 192_000, 352_800, 384_000, 705_600, 768_000];

    /// <summary>
    /// The machine epsilon of a double, the distance from 1 to the next value
    /// </summary>
    private static readonly double s_machineEpsilon = Math.BitIncrement(1.0) - 1.0;

    #endregion

    #region Public methods

    /// <summary>
    /// The uploaded variant closest to <paramref name="target"/> by rate ratio; at equal ratios the higher rate wins
    /// </summary>
    /// <param name="uploaded">The rates of the uploaded variants</param>
    /// <param name="target">The rate to generate</param>
    /// <returns>The rate of the closest uploaded variant; <see langword="null"/> when there is none</returns>
    public static uint? NearestSource(IEnumerable<uint> uploaded, uint target)
    {
        uint? best = null;
        foreach (uint candidate in uploaded)
        {
            if (best is not uint current)
            {
                best = candidate;
                continue;
            }
            // The ratios compare as fractions: candidate wins when its ratio is smaller, or equal at a higher rate
            ulong left = (ulong)Math.Max(candidate, target) * Math.Min(current, target);
            ulong right = (ulong)Math.Max(current, target) * Math.Min(candidate, target);
            if (left < right || (left == right && candidate > current))
                best = candidate;
        }
        return best;
    }

    /// <summary>
    /// Resamples every channel from <paramref name="source"/> to <paramref name="target"/> Hz and rescales it by
    /// <c>source / target</c>, so the sum of the coefficients, and with it the gain of the impulse, does not
    /// change
    /// </summary>
    /// <param name="channels">The coefficients of each channel of the source</param>
    /// <param name="source">The rate of the source, in Hz</param>
    /// <param name="target">The rate of the variant, in Hz</param>
    /// <param name="cancellation">Stops the generation</param>
    /// <returns>The coefficients of each channel of the variant</returns>
    /// <remarks>
    /// The filter is a Kaiser-windowed sinc at linear phase. The variant extends on both sides of the source by
    /// the one-sided reach of the filter, so its ringing at the edges is kept; the leading side is then grown
    /// until the <c>fir</c> origin of the source, <c>len-1-(len&gt;&gt;1)</c>, falls on a sample of the target
    /// grid, and the variant is made symmetric around it: it has odd length with its own origin at that very
    /// instant, so the impulse keeps its position in time without any fractional delay. Every coefficient is the
    /// source convolved with the filter evaluated at its exact offset: the outputs that share the fractional
    /// position on the source grid share one row of filter values. Sums are compensated, so their rounding stays
    /// below the stop band.
    /// </remarks>
    /// <exception cref="EngineError">The variant would be too long, or a coefficient is out of range</exception>
    /// <exception cref="OperationCanceledException">The generation was cancelled</exception>
    public static Task<double[][]> ResampleAsync(double[][] channels, uint source, uint target, CancellationToken cancellation)
    {
        long taps = channels[0].Length;
        // The lower rate over the source rate
        double ratio = Math.Min((double)target / source, 1.0);
        // Half width of the window, in samples of the lower rate
        double half = (AttenuationDb - 8.0) / (2.285 * 2.0 * Math.PI * TransitionCycles) / 2.0;
        long reach = (long)Math.Ceiling(half / ratio) + 1;
        long divisor = source;
        long other = target;
        while (other != 0)
        {
            long remainder = divisor % other;
            divisor = other;
            other = remainder;
        }
        long sourceStep = source / divisor;
        long targetStep = target / divisor;
        long sourceOrigin = taps - 1 - (taps >> 1);
        long originInput = (reach + 1 + sourceOrigin + sourceStep - 1) / sourceStep * sourceStep;
        // Source samples between the first instant of the variant and the first tap of the source
        long leading = originInput - sourceOrigin;
        // Index of the `fir` origin in the variant
        long origin = originInput / sourceStep * targetStep;
        long expected = 2 * origin + 1;
        if (expected > ImpulseLibrary.MaxVariantTaps)
            throw EngineError.Unprocessable("variant_too_long", new ErrorParameter("rate", target), new ErrorParameter("taps", expected), new ErrorParameter("max", ImpulseLibrary.MaxVariantTaps));
        double beta = 0.1102 * (AttenuationDb - 8.7);
        ResampleLayout layout = new ResampleLayout(taps, ratio, half, sourceStep, targetStep, leading, expected, (double)source / target, beta, BesselI0(beta));
        return Task.Run(() =>
        {
            double[][] result = channels.Select(_ => new double[expected]).ToArray();
            // The outputs `phase`, `phase + targetStep`, ... share the fractional position on the source grid and
            // step by `sourceStep` source samples
            int phases = (int)Math.Min(targetStep, expected);
            Parallel.For(
                0,
                phases,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(Environment.ProcessorCount / 2, 1), CancellationToken = cancellation },
                phase => ResamplePhase(channels, result, layout, phase));
            if (result.Any(channel => channel.Any(value => !double.IsFinite(value) || Math.Abs(value) > ImpulseLibrary.MaxCoefficientAbs)))
                throw EngineError.Unprocessable("generation_failed");
            return result;
        }, cancellation);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Computes the outputs <paramref name="phase"/>, <c>phase + targetStep</c>, ... of every channel: they share
    /// one row of filter values
    /// </summary>
    /// <param name="channels">The coefficients of the source</param>
    /// <param name="result">The coefficients of the variant, written in place</param>
    /// <param name="layout">The grids of the source and of the variant</param>
    /// <param name="phase">The first output of the phase</param>
    private static void ResamplePhase(double[][] channels, double[][] result, ResampleLayout layout, int phase)
    {
        double cutoff = 1.0 - TransitionCycles;
        long targetStep = layout.TargetStep;
        long position = phase * layout.SourceStep - layout.Leading * targetStep;
        // Euclidean division: the fraction is never negative
        long first = position / targetStep;
        long fraction = position % targetStep;
        if (fraction < 0)
        {
            fraction += targetStep;
            first--;
        }
        double span = layout.Half / layout.Ratio;
        double at = (double)fraction / targetStep;
        long low = (long)Math.Ceiling(at - span);
        long high = (long)Math.Floor(at + span);
        double[] filter = new double[high - low + 1];
        for (long offset = low; offset <= high; offset++)
        {
            // The distance from the output instant to the source sample, in lower-rate samples
            double x = (double)(fraction - offset * targetStep) / targetStep * layout.Ratio;
            double y = x / layout.Half;
            if (Math.Abs(y) >= 1.0)
                continue;
            double sinc = x == 0.0 ? cutoff : Math.Sin(cutoff * Math.PI * x) / (Math.PI * x);
            filter[offset - low] = layout.Ratio * sinc * BesselI0(layout.Beta * Math.Sqrt(1.0 - y * y)) / layout.WindowScale;
        }
        for (long output = phase, step = 0; output < layout.Expected; output += targetStep, step++)
        {
            long start = first + step * layout.SourceStep + low;
            long skip = Math.Max(-start, 0);
            long end = Math.Min(start + filter.Length, layout.Taps);
            for (int channel = 0; channel < channels.Length; channel++)
            {
                if (end <= start + skip)
                    continue;
                double sum = 0.0;
                double compensation = 0.0;
                for (long index = start + skip; index < end; index++)
                    AddCompensated(ref sum, ref compensation, channels[channel][index] * filter[index - start]);
                result[channel][output] = (sum + compensation) * layout.Scale;
            }
        }
    }

    /// <summary>
    /// The power series of the modified Bessel function of order zero, whose terms are positive and fall below the
    /// rounding of the sum; summed with Neumaier's compensation
    /// </summary>
    /// <returns>The value of the function at <paramref name="x"/></returns>
    /// <param name="x">The argument</param>
    private static double BesselI0(double x)
    {
        double quarter = x * x / 4.0;
        double term = 1.0;
        double total = 0.0;
        double k = 0.0;
        double sum = 0.0;
        double compensation = 0.0;
        while (true)
        {
            if (k > 0.0)
                term *= quarter / (k * k);
            k += 1.0;
            total += term;
            if (!(term >= total * s_machineEpsilon * s_machineEpsilon))
                return sum + compensation;
            AddCompensated(ref sum, ref compensation, term);
        }
    }

    /// <summary>
    /// Adds <paramref name="term"/> to <paramref name="sum"/> with Neumaier's compensation, kept in <paramref name="compensation"/>
    /// </summary>
    /// <param name="sum">The running sum</param>
    /// <param name="compensation">The running compensation of the rounding</param>
    /// <param name="term">The value to add</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddCompensated(ref double sum, ref double compensation, double term)
    {
        double next = sum + term;
        compensation += Math.Abs(sum) >= Math.Abs(term) ? (sum - next) + term : (term - next) + sum;
        sum = next;
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// The grids of a resampling
    /// </summary>
    /// <param name="Taps">Taps per channel of the source</param>
    /// <param name="Ratio">The lower rate over the source rate</param>
    /// <param name="Half">Half width of the window, in samples of the lower rate</param>
    /// <param name="SourceStep">Source samples per period of the two grids</param>
    /// <param name="TargetStep">Variant samples per period of the two grids</param>
    /// <param name="Leading">Source samples between the first instant of the variant and the first tap of the source</param>
    /// <param name="Expected">Taps per channel of the variant</param>
    /// <param name="Scale">The factor that keeps the sum of the coefficients</param>
    /// <param name="Beta">The shape of the Kaiser window</param>
    /// <param name="WindowScale">The value of the window at its centre</param>
    private sealed record ResampleLayout(
        long Taps,
        double Ratio,
        double Half,
        long SourceStep,
        long TargetStep,
        long Leading,
        long Expected,
        double Scale,
        double Beta,
        double WindowScale);

    #endregion
}
