// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Impulses;
using MathNet.Numerics.IntegralTransforms;
using System.Numerics;

namespace LuxDsp.Engine.Profiles;

/// <summary>
/// The response of a FIR at any frequency, referred to its origin. It is interpolated between the bins of a transform
/// at least <see cref="Oversampling"/> times as long as the FIR, with an error below one ten-millionth of its peak.
/// </summary>
internal sealed class FirResponse
{
    #region Constants

    /// <summary>
    /// Transform points per tap, at least
    /// </summary>
    public const int Oversampling = 4;

    /// <summary>
    /// Bins an interpolated value is computed from
    /// </summary>
    private const int Nodes = 16;

    #endregion

    #region Static fields

    /// <summary>
    /// The constant factor of the Lagrange weight of each node
    /// </summary>
    private static readonly double[] s_factors = Factors();

    #endregion

    #region Fields

    /// <summary>
    /// The length of the transform, a power of two
    /// </summary>
    private readonly int _length;

    /// <summary>
    /// The response at the bins from DC to Nyquist
    /// </summary>
    private readonly Complex[] _bins;

    #endregion

    #region Constructor

    /// <summary>
    /// The response of the FIR with these coefficients
    /// </summary>
    /// <param name="coefficients">The coefficients</param>
    public FirResponse(double[] coefficients)
    {
        // The bins of the long transform are those of shorter ones, each shifted by a bin of the long one
        int part = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(coefficients.Length, Nodes));
        this._length = part * Oversampling;
        this._bins = new Complex[this._length / 2 + 1];
        long origin = FirOrigin.Index(coefficients.Length);
        Complex[] spectrum = new Complex[part];
        for (int shift = 0; shift < Oversampling; shift++)
        {
            for (int tap = 0; tap < coefficients.Length; tap++)
                spectrum[tap] = coefficients[tap] * this.Turn(-(long)shift * tap);
            Array.Clear(spectrum, coefficients.Length, part - coefficients.Length);
            Fourier.Forward(spectrum, FourierOptions.NoScaling);
            for (int bin = shift; bin < this._bins.Length; bin += Oversampling)
                this._bins[bin] = spectrum[bin / Oversampling] * this.Turn(bin * origin);
        }
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The response at a frequency
    /// </summary>
    /// <param name="cycles">The frequency, in cycles per sample, from 0 to 0.5</param>
    /// <returns>The response</returns>
    public Complex At(double cycles)
    {
        double position = cycles * this._length;
        int below = (int)position;
        int first = below - (Nodes / 2 - 1);
        double offset = position - first;

        // The weight of a node is the product of the distances from the other ones, by its constant factor
        Span<double> before = stackalloc double[Nodes];
        double product = 1.0;
        for (int node = 0; node < Nodes; node++)
        {
            before[node] = product;
            product *= offset - node;
        }

        Complex value = Complex.Zero;
        product = 1.0;
        for (int node = Nodes - 1; node >= 0; node--)
        {
            value += this.Bin(first + node) * (before[node] * product * s_factors[node]);
            product *= offset - node;
        }

        return value;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The constant factor of the weight of each node: the inverse of the product of its distances from the other ones
    /// </summary>
    /// <returns>The factors</returns>
    private static double[] Factors()
    {
        double[] factors = new double[Nodes];
        for (int node = 0; node < Nodes; node++)
        {
            double product = 1.0;
            for (int other = 0; other < Nodes; other++)
            {
                if (other != node)
                    product *= node - other;
            }

            factors[node] = 1.0 / product;
        }

        return factors;
    }

    /// <summary>
    /// The unit number turned by <paramref name="steps"/> parts of the circle, one per point of the transform
    /// </summary>
    /// <param name="steps">The parts, of any sign and number</param>
    /// <returns>The number</returns>
    private Complex Turn(long steps) =>
        Complex.FromPolarCoordinates(1.0, Math.Tau * (steps & (this._length - 1)) / this._length);

    /// <summary>
    /// The response at a bin; past DC and Nyquist it is the conjugate of the mirrored bin
    /// </summary>
    /// <param name="bin">The bin, less than half the transform past either end</param>
    /// <returns>The response</returns>
    private Complex Bin(int bin)
    {
        if (bin < 0)
            return Complex.Conjugate(this._bins[-bin]);
        return bin < this._bins.Length ? this._bins[bin] : Complex.Conjugate(this._bins[this._length - bin]);
    }

    #endregion
}
