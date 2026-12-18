// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Impulses;
using LuxHPA.Common;
using System.Text;

namespace LuxDsp.Engine.Profiles;

/// <summary>
/// Binding of a compiled chain to the impulse files on disk
/// </summary>
internal static class Preparation
{
    #region Public methods

    /// <summary>
    /// Binds the chain to the impulse files it reads: every FIR argument is replaced by the validated private
    /// file. Returns the digest of each bound file, in chain order.
    /// </summary>
    /// <param name="storage">The storage of the impulse files</param>
    /// <param name="chain">The compiled chain</param>
    /// <returns>The digest of each bound file, in chain order</returns>
    /// <exception cref="InvalidOperationException">An impulse file is invalid</exception>
    public static List<string> BindImpulseFiles(ImpulseStorage storage, CompiledChain chain)
    {
        List<string> digests = new List<string>();
        foreach (Stage stage in chain.Stages)
        {
            foreach (FirKernel kernel in stage.Kernels)
            {
                string selected;
                try
                {
                    selected = storage.ValidatePrivateRegularFile(kernel.Path);
                }
                catch (EngineError error)
                {
                    throw new InvalidOperationException($"FIR impulse file is invalid: {error.Message}", error);
                }

                if (kernel.Effect >= stage.Effects.Count || kernel.Argument >= stage.Effects[kernel.Effect].Count)
                    throw new InvalidOperationException("compiled FIR argument index is invalid");

                stage.Effects[kernel.Effect][kernel.Argument] = $"{kernel.Branch}={selected}";
                digests.Add(kernel.Sha256);
            }
        }

        return digests;
    }

    /// <summary>
    /// Adds the headroom of a chain whose profile computes it, once its impulse files are bound: the peak gain of
    /// the chain plus <paramref name="marginDb"/>, inverted and rounded down to 0.01 dB, when that is above 0 dB.
    /// <paramref name="digests"/> are the bound files and <paramref name="fingerprint"/> the engine that exports
    /// the filter coefficients. Returns the headroom in dB.
    /// </summary>
    /// <param name="analyzer">The analyzer of the peak gain</param>
    /// <param name="chain">The compiled chain, with its impulse files bound</param>
    /// <param name="digests">The digests of the bound files</param>
    /// <param name="fingerprint">The engine that exports the filter coefficients</param>
    /// <param name="marginDb">The margin added to the peak gain</param>
    /// <param name="cancellation">Cancels the analysis</param>
    /// <returns>The headroom, in dB; 0 when the chain needs none</returns>
    /// <exception cref="InvalidOperationException">The response of the chain cannot be computed</exception>
    public static async Task<double> AddAutoHeadroomAsync(
        ResponseAnalyzer analyzer,
        CompiledChain chain,
        IReadOnlyList<string> digests,
        string fingerprint,
        double marginDb,
        CancellationToken cancellation)
    {
        // The key is the JSON of these fields with sorted keys
        StringBuilder key = new StringBuilder("{\"algorithm\":\"peak-gain-v2\",\"channels\":")
            .Append(chain.Channels)
            .Append(",\"effects\":").Append(ResponseAnalyzer.JsonStrings(chain.EffectArgs()))
            .Append(",\"impulses\":").Append(ResponseAnalyzer.JsonStrings(digests))
            .Append(",\"rate_hz\":").Append(chain.RateHz)
            .Append(",\"sox_fingerprint\":").Append(ResponseAnalyzer.JsonString(fingerprint))
            .Append('}');
        double peak = await analyzer.PeakGainDbAsync(chain, Support.Sha256Hex(key.ToString()), cancellation);
        double excess = Math.Ceiling((peak + marginDb) * 100.0) / 100.0;
        double headroom = excess > 0.0 ? -excess : 0.0;
        chain.AddHeadroom(headroom, true);
        return headroom;
    }

    #endregion
}
