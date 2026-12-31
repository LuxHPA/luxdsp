// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Engine.Profiles;

/// <summary>
/// The search of the highest gain of a chain: from its gain at the points of a grid, between the points where it may
/// rise above the highest one found
/// </summary>
internal sealed class GainPeak
{
    #region Constants

    /// <summary>
    /// Relative difference below which two gains are the same
    /// </summary>
    private const double Tolerance = 1e-8;

    /// <summary>
    /// Width below which an interval is not divided further, relative to the highest frequency of the grid
    /// </summary>
    private const double NarrowestInterval = 1e-14;

    /// <summary>
    /// Parts each side of a peak is divided into
    /// </summary>
    private const int Divisions = 8;

    /// <summary>
    /// Points a divided peak has, its ends included
    /// </summary>
    private const int PeakPoints = 2 * Divisions + 1;

    /// <summary>
    /// Peaks divided at once
    /// </summary>
    private const int Batch = 1024;

    /// <summary>
    /// Frequencies a task computes the gain at
    /// </summary>
    private const int SliceLength = 8192;

    #endregion

    #region Fields

    /// <summary>
    /// The linear gain of the chain at each of the frequencies it receives
    /// </summary>
    private readonly Func<double[], double[]> _gains;

    /// <summary>
    /// Cancels the search
    /// </summary>
    private readonly CancellationToken _cancellation;

    #endregion

    #region Constructor

    /// <summary>
    /// A search of the peak of a gain
    /// </summary>
    /// <param name="gains">The linear gain at each of the frequencies it receives; called by several threads</param>
    /// <param name="cancellation">Cancels the search</param>
    public GainPeak(Func<double[], double[]> gains, CancellationToken cancellation)
    {
        this._gains = gains;
        this._cancellation = cancellation;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The highest gain
    /// </summary>
    /// <param name="grid">Frequencies of the gain, DC and Nyquist among them</param>
    /// <param name="added">More frequencies the search starts from</param>
    /// <returns>
    /// The highest gain at the frequencies of <paramref name="grid"/>, or the one found elsewhere when it is higher by
    /// more than the rounding of the computation
    /// </returns>
    /// <exception cref="OperationCanceledException">The search was cancelled</exception>
    public double Find(double[] grid, IEnumerable<double> added)
    {
        double onGrid = this.Compute(grid).Max();
        double[] ordered = [.. grid, .. added];
        Array.Sort(ordered);
        double[] frequencies = ordered
            .Where((frequency, index) => index == 0 || frequency != ordered[index - 1])
            .ToArray();
        double[] gains = this.Compute(frequencies);
        double highest = gains.Max();
        double narrowest = frequencies[^1] * NarrowestInterval;

        // The peaks with the highest bound come first: the more they raise the highest gain, the fewer are divided
        PriorityQueue<Peak, double> peaks = new PriorityQueue<Peak, double>();
        for (int index = 0; index < frequencies.Length; index++)
            AddPeak(peaks, frequencies, gains, index, highest);
        while (peaks.Count > 0)
        {
            List<Peak> divided = new List<Peak>(Batch);
            while (divided.Count < Batch && peaks.TryDequeue(out Peak? peak, out _))
            {
                if (peak.Bound > highest * (1.0 + Tolerance) && peak.Upper - peak.Lower > narrowest)
                    divided.Add(peak);
            }

            double[] points = divided.SelectMany(Points).ToArray();
            gains = this.Compute(points);
            highest = Math.Max(highest, gains.DefaultIfEmpty().Max());
            for (int index = 0; index < divided.Count; index++)
            {
                Range range = (index * PeakPoints)..((index + 1) * PeakPoints);
                double[] local = gains[range];
                AddPeak(peaks, points[range], local, Array.IndexOf(local, local.Max()), highest);
            }
        }

        return highest > onGrid * (1.0 + Tolerance) ? highest : onGrid;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Adds the point at <paramref name="index"/> to <paramref name="peaks"/> when its gain is not below the one of
    /// its neighbours and may rise above <paramref name="highest"/> between them. The gain is symmetric around DC and
    /// Nyquist, so the missing neighbour of an end is the mirror of the other one.
    /// </summary>
    /// <param name="peaks">The peaks to divide</param>
    /// <param name="frequencies">The frequencies, ascending</param>
    /// <param name="gains">The gain at each frequency</param>
    /// <param name="index">The point</param>
    /// <param name="highest">The highest gain found</param>
    private static void AddPeak(
        PriorityQueue<Peak, double> peaks,
        double[] frequencies,
        double[] gains,
        int index,
        double highest)
    {
        int below = index > 0 ? index - 1 : index + 1;
        int above = index < gains.Length - 1 ? index + 1 : index - 1;
        double gain = gains[index];
        if (gain < gains[below] || gain < gains[above])
            return;

        // Between the points of a cosine sampled at eight points or more per period the gain rises by less than half
        // of its second difference
        double bound = gain + (2.0 * gain - gains[below] - gains[above]) / 2.0;
        if (bound > highest * (1.0 + Tolerance))
        {
            double lower = frequencies[Math.Min(below, index)];
            double upper = frequencies[Math.Max(above, index)];
            peaks.Enqueue(new Peak(lower, frequencies[index], upper, bound), -bound);
        }
    }

    /// <summary>
    /// The points that divide each side of <paramref name="peak"/>, with its ends and its centre
    /// </summary>
    /// <param name="peak">The peak</param>
    /// <returns>The frequencies, ascending</returns>
    private static IEnumerable<double> Points(Peak peak)
    {
        for (int part = 0; part < Divisions; part++)
            yield return peak.Lower + (peak.Centre - peak.Lower) * part / Divisions;
        yield return peak.Centre;
        for (int part = 1; part <= Divisions; part++)
            yield return peak.Centre + (peak.Upper - peak.Centre) * part / Divisions;
    }

    /// <summary>
    /// The gain at each frequency, on half of the processors
    /// </summary>
    /// <param name="frequencies">The frequencies</param>
    /// <returns>The gains</returns>
    /// <exception cref="OperationCanceledException">The search was cancelled</exception>
    private double[] Compute(double[] frequencies)
    {
        double[] gains = new double[frequencies.Length];
        try
        {
            Parallel.For(
                0,
                (frequencies.Length + SliceLength - 1) / SliceLength,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Max(Environment.ProcessorCount / 2, 1),
                    CancellationToken = this._cancellation,
                },
                slice =>
                {
                    int start = slice * SliceLength;
                    int end = Math.Min(start + SliceLength, frequencies.Length);
                    this._gains(frequencies[start..end]).CopyTo(gains, start);
                });
        }
        catch (AggregateException error)
        {
            throw error.InnerExceptions[0];
        }

        return gains;
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A point whose gain is not below the one of its neighbours
    /// </summary>
    /// <param name="Lower">The neighbour below</param>
    /// <param name="Centre">The point</param>
    /// <param name="Upper">The neighbour above</param>
    /// <param name="Bound">The highest gain expected between the neighbours</param>
    private sealed record Peak(double Lower, double Centre, double Upper, double Bound);

    #endregion
}
