// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Api;

namespace LuxDsp.Ui.Components;

/// <summary>
/// A frequency response as <see cref="ResponseGraph"/> draws it: one transfer per channel path
/// </summary>
/// <param name="FrequencyHz">The analysed frequencies, ascending</param>
/// <param name="Transfers">The paths from an input to an output</param>
public sealed record ResponseGraphData(IReadOnlyList<double> FrequencyHz, IReadOnlyList<ResponseGraphTransfer> Transfers)
{
    #region Constructor

    /// <summary>
    /// The response of a profile or of one of its elements, with the paths named after their channels
    /// </summary>
    /// <param name="response">The response the server computed</param>
    public ResponseGraphData(ProfileResponse response)
        : this(response.FrequencyHz, [.. response.Transfers.Select(transfer => new ResponseGraphTransfer(
            transfer.InputChannel, transfer.OutputChannel, transfer.MagnitudeDb, transfer.PhaseRad))])
    {
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Whether <paramref name="other"/> draws the same curves: the same frequencies and the same transfers
    /// </summary>
    /// <param name="other">The other response</param>
    /// <returns><see langword="true"/> when it holds the same lists, so nothing has to be computed again</returns>
    public bool HasSameCurves(ResponseGraphData? other)
    {
        return other is not null && ReferenceEquals(this.FrequencyHz, other.FrequencyHz) && this.Transfers.SequenceEqual(other.Transfers);
    }

    #endregion
}

/// <summary>
/// The response from one input channel to one output channel, at each analysed frequency
/// </summary>
/// <param name="InputChannel">The input, from 1</param>
/// <param name="OutputChannel">The output, from 1</param>
/// <param name="MagnitudeDb">The magnitude; <see langword="null"/> where it is zero</param>
/// <param name="PhaseRad">The phase</param>
/// <param name="Label">
/// The name of the path in place of «input → output», for paths that are not a channel pair, as the channels of an
/// impulse file
/// </param>
public sealed record ResponseGraphTransfer(
    ushort InputChannel,
    ushort OutputChannel,
    IReadOnlyList<double?> MagnitudeDb,
    IReadOnlyList<double> PhaseRad,
    string? Label = null);

/// <summary>
/// A new frequency and gain for an EQ band moved on the graph
/// </summary>
/// <param name="Id">The id of the band</param>
/// <param name="FrequencyHz">The new frequency</param>
/// <param name="GainDb">The new gain; 0 for the shapes without one</param>
public sealed record ResponseGraphBandChange(string Id, double FrequencyHz, double GainDb);

/// <summary>
/// A new Q for an EQ band pinched or turned with the wheel on the graph
/// </summary>
/// <param name="Id">The id of the band</param>
/// <param name="Q">The new Q, rounded to hundredths and not yet within the accepted range</param>
public sealed record ResponseGraphBandQChange(string Id, double Q);

/// <summary>
/// A new frequency and gain for a curve knot moved on the graph
/// </summary>
/// <param name="Index">The position of the knot in <see cref="ResponseGraph.Knots"/></param>
/// <param name="FrequencyHz">The new frequency</param>
/// <param name="GainDb">The new gain</param>
public sealed record ResponseGraphKnotChange(int Index, double FrequencyHz, double GainDb);
