// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Pipeline;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The time a chain takes to flush what it holds, at the speed measured in the stream
/// </summary>
public sealed class StreamMetersTests
{
    #region Public methods

    /// <summary>
    /// A chain that holds four seconds of audio takes them at its measured speed, and in real time before a read of
    /// its output tells one: a read that waited and returned less than a frame tells none
    /// </summary>
    /// <param name="produced">The seconds of audio the reads of the output returned</param>
    /// <param name="waited">The seconds they waited</param>
    /// <param name="expected">The seconds the flush takes</param>
    [Theory]
    [InlineData(0, 0, 4)]
    [InlineData(0, 0.5, 4)]
    [InlineData(1, 0.5, 2)]
    public void TheFlushTakesTheMeasuredSpeed(double produced, double waited, double expected)
    {
        StreamMeters meters = new StreamMeters(new FrontBuffer(new Front.Pcm(44_100)), 1, () => false);
        ChainProbe probe = meters.StartChain(1);
        probe.Read(4);
        probe.Produced(produced, TimeSpan.FromSeconds(waited));

        Assert.Equal(expected, meters.ChainFlushSeconds());
        Assert.Equal(produced > 0 ? 4 / expected : null, meters.View().Chain!.Speed);
    }

    #endregion
}
