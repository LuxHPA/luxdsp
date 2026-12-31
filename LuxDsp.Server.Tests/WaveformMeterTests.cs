// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Pipeline;
using System.Runtime.InteropServices;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The levels the meter of a stream gives from the blocks of PCM and DSD the feeder reads
/// </summary>
public sealed class WaveformMeterTests
{
    #region Constants

    /// <summary>
    /// The PCM rate of the tests
    /// </summary>
    private const uint PcmRate = 44_100;

    /// <summary>
    /// Frames of a step at <see cref="PcmRate"/>
    /// </summary>
    private const int PcmStep = 11_025;

    /// <summary>
    /// Frames of a step of PCM at 176.4 kHz, which carries the DoP of DSD64
    /// </summary>
    private const int DopStep = 44_100;

    /// <summary>
    /// The DSD64 bit rate
    /// </summary>
    private const uint Dsd64 = 2_822_400;

    #endregion

    #region Public methods

    /// <summary>
    /// A sine at −6 dBFS, an RMS of −9 dBFS, gives about 214 in each step, silence the lowest byte above zero
    /// </summary>
    [Fact]
    public void ASineAtMinusSixDbAndSilenceGiveTheirLevels()
    {
        WaveformMeter meter = new WaveformMeter(new Front.Pcm(PcmRate), () => true);
        meter.Start(1);
        double amplitude = Math.Pow(10, -6 / 20.0);
        meter.Measure(Pcm(PcmStep * 2, frame => amplitude * Math.Sin(2 * Math.PI * 1000 * frame / PcmRate), _ => 0));

        List<WaveformPoint> points = Read(meter);
        Assert.Equal(2, points.Count);
        Assert.All(points, point => Assert.InRange(point.Left, 213, 215));
        Assert.All(points, point => Assert.Equal(1, point.Right));
        Assert.Equal([0ul, (ulong)PcmStep], points.Select(point => point.Unit));
    }

    /// <summary>
    /// A loud step lifts only its channel and only its step, at the level of its RMS, while a single loud sample in a
    /// step of silence stays near the floor
    /// </summary>
    [Fact]
    public void ALoudStepLiftsItsChannelAndStepOnly()
    {
        WaveformMeter meter = new WaveformMeter(new Front.Pcm(PcmRate), () => true);
        meter.Start(1);
        meter.Measure(Pcm(PcmStep * 3, _ => 0, frame => frame / PcmStep == 1 ? (frame % 2 == 0 ? -0.5 : 0.5) : frame == 17 ? 1 : 0));

        List<WaveformPoint> points = Read(meter);
        Assert.Equal([1, WaveformMeter.Level(0.5), 1], points.Select(point => point.Right));
        Assert.All(points, point => Assert.Equal(1, point.Left));
    }

    /// <summary>
    /// Blocks that straddle steps, of a length no step divides, give the same points as one block, and the end of the
    /// track inside a step gives a last short point
    /// </summary>
    [Fact]
    public void BlocksAcrossStepsAndAnEndInsideAStepGiveTheirPoints()
    {
        byte[] audio = Pcm(PcmStep * 2 + 100, frame => (frame % 997) / 1000.0, frame => -(frame % 499) / 1000.0);
        WaveformMeter whole = new WaveformMeter(new Front.Pcm(PcmRate), () => true);
        whole.Start(1);
        whole.Measure(audio);
        whole.Complete();
        WaveformMeter blocks = new WaveformMeter(new Front.Pcm(PcmRate), () => true);
        blocks.Start(1);
        for (int offset = 0; offset < audio.Length; offset += 7_000 * Front.PcmFrameBytes)
            blocks.Measure(audio.AsSpan(offset, Math.Min(7_000 * Front.PcmFrameBytes, audio.Length - offset)));
        blocks.Complete();

        List<WaveformPoint> points = Read(blocks);
        Assert.Equal(Read(whole), points);
        Assert.Equal([0ul, (ulong)PcmStep, (ulong)PcmStep * 2], points.Select(point => point.Unit));
    }

    /// <summary>
    /// A new track starts its steps from its own first unit and carries its id
    /// </summary>
    [Fact]
    public void ANewTrackStartsItsOwnSteps()
    {
        WaveformMeter meter = new WaveformMeter(new Front.Pcm(PcmRate), () => true);
        meter.Start(1);
        meter.Measure(Pcm(PcmStep + 10, _ => 0.5, _ => 0.5));
        meter.Complete();
        meter.Start(2);
        meter.Measure(Pcm(PcmStep, _ => 1, _ => 1));

        Assert.Equal([(1ul, 0ul), (1ul, (ulong)PcmStep), (2ul, 0ul)], Read(meter).Select(point => (point.TrackId, point.Unit)));
    }

    /// <summary>
    /// DSD64 and DSD256 carrying a sine at −6 dB, a density that swings halfway to all ones and all zeros,
    /// an RMS of −9 dB, give a level within a few dB of it
    /// </summary>
    /// <param name="multiple">The multiple of DSD64</param>
    [Theory]
    [InlineData(1u)]
    [InlineData(4u)]
    public void ADsdSineGivesItsLevelWithinAFewDb(uint multiple)
    {
        uint rate = Dsd64 * multiple;
        WaveformMeter meter = new WaveformMeter(new Front.Dsd(rate), () => true);
        meter.Start(1);
        meter.Measure(Dsd(rate, (int)(rate / 2), seconds => 0.5 * Math.Sin(2 * Math.PI * 100 * seconds), _ => 0));

        List<WaveformPoint> points = Read(meter);
        Assert.Equal(2, points.Count);
        Assert.All(points, point => Assert.InRange(point.Left, WaveformMeter.Level(Math.Pow(10, -12 / 20.0)), WaveformMeter.Level(Math.Pow(10, -6 / 20.0))));
        Assert.All(points, point => Assert.True(point.Right < WaveformMeter.Level(Math.Pow(10, -30 / 20.0))));
    }

    /// <summary>
    /// PCM carrying DoP, the markers 0x05 and 0xFA alternating in the high byte, gives no points, also when a block ends
    /// one to three frames after the start of a step
    /// </summary>
    /// <param name="blockFrames">The frames of each block</param>
    [Theory]
    [InlineData(DopStep * 4)]
    [InlineData(DopStep + 1)]
    [InlineData(DopStep + 2)]
    [InlineData(DopStep + 3)]
    [InlineData(1)]
    public void DopGivesNoPoints(int blockFrames)
    {
        WaveformMeter meter = new WaveformMeter(new Front.Pcm(DopStep * 4), () => true);
        meter.Start(1);
        static double Dop(int frame) => (((frame % 2 == 0 ? 0x05 : 0xFA) << 16 | 0x6996) << 8 >> 8) / (double)(1 << 23);
        byte[] audio = Pcm(DopStep * 4, Dop, Dop);
        foreach (byte[] block in audio.Chunk(blockFrames * Front.PcmFrameBytes))
            meter.Measure(block);

        Assert.Empty(Read(meter));
    }

    /// <summary>
    /// PCM whose first frames look like DoP but not its fourth is measured whole, also a frame at a time
    /// </summary>
    /// <param name="blockFrames">The frames of each block</param>
    [Theory]
    [InlineData(PcmStep)]
    [InlineData(1)]
    public void PcmThatStartsLikeDopIsMeasured(int blockFrames)
    {
        WaveformMeter meter = new WaveformMeter(new Front.Pcm(PcmRate), () => true);
        meter.Start(1);
        static double Sample(int frame) => frame < 3 ? (frame % 2 == 0 ? 0x05 : -0x06) / 128.0 : 0.5;
        foreach (byte[] block in Pcm(PcmStep, Sample, Sample).Chunk(blockFrames * Front.PcmFrameBytes))
            meter.Measure(block);

        WaveformPoint point = Assert.Single(Read(meter));
        Assert.Equal(WaveformMeter.Level(0.5), point.Left);
        Assert.Equal(WaveformMeter.Level(0.5), point.Right);
    }

    /// <summary>
    /// A reader that falls behind the ring gets the newest points but one slot, which the feeder may be writing
    /// </summary>
    [Fact]
    public void AReaderBehindTheRingLeavesTheSlotBeingWritten()
    {
        WaveformMeter meter = new WaveformMeter(new Front.Pcm(8), () => true);
        meter.Start(1);
        meter.Measure(Pcm(3000 * 2, _ => 0.5, _ => 0.5));

        List<WaveformPoint> points = Read(meter);
        Assert.Equal(1023, points.Count);
        Assert.Equal((3000ul - 1023) * 2, points[0].Unit);
        Assert.Equal(2999ul * 2, points[^1].Unit);
    }

    /// <summary>
    /// With the switch off the meter gives no points; on again, it measures from the next step
    /// </summary>
    [Fact]
    public void TheSwitchOffGivesNoPoints()
    {
        bool enabled = false;
        WaveformMeter meter = new WaveformMeter(new Front.Pcm(PcmRate), () => enabled);
        meter.Start(1);
        meter.Measure(Pcm(PcmStep * 2, _ => 0.5, _ => 0.5));
        Assert.Empty(Read(meter));

        enabled = true;
        meter.Measure(Pcm(PcmStep * 2, _ => 0.5, _ => 0.5));
        Assert.Equal([(ulong)PcmStep * 3], Read(meter).Select(point => point.Unit));
    }

    /// <summary>
    /// Measuring a block of PCM or of DSD allocates nothing
    /// </summary>
    [Fact]
    public void MeasuringAllocatesNothing()
    {
        byte[] pcm = Pcm(2048, frame => Math.Sin(frame), frame => Math.Cos(frame));
        byte[] dsd = new byte[PipelineFormat.ReadBytes];
        Random.Shared.NextBytes(dsd);
        WaveformMeter pcmMeter = new WaveformMeter(new Front.Pcm(PcmRate), () => true);
        WaveformMeter dsdMeter = new WaveformMeter(new Front.Dsd(Dsd64), () => true);
        pcmMeter.Start(1);
        dsdMeter.Start(1);
        pcmMeter.Measure(pcm);
        dsdMeter.Measure(dsd);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < 200; index++)
        {
            pcmMeter.Measure(pcm);
            dsdMeter.Measure(dsd);
        }
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The points the meter wrote
    /// </summary>
    /// <param name="meter">The meter</param>
    /// <returns>The points</returns>
    private static List<WaveformPoint> Read(WaveformMeter meter)
    {
        List<WaveformPoint> points = [];
        meter.Read(0, points);
        return points;
    }

    /// <summary>
    /// Interleaved stereo float 64 of <paramref name="frames"/> frames
    /// </summary>
    /// <param name="frames">The frames</param>
    /// <param name="left">The left sample of a frame</param>
    /// <param name="right">The right sample of a frame</param>
    /// <returns>The bytes</returns>
    private static byte[] Pcm(int frames, Func<int, double> left, Func<int, double> right)
    {
        double[] samples = new double[frames * 2];
        for (int frame = 0; frame < frames; frame++)
        {
            samples[frame * 2] = left(frame);
            samples[frame * 2 + 1] = right(frame);
        }
        return MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
    }

    /// <summary>
    /// Stereo DSD of <paramref name="bits"/> bits per channel from a first-order modulator of each channel's signal
    /// </summary>
    /// <param name="rate">The bit rate</param>
    /// <param name="bits">The bits per channel, a multiple of 8</param>
    /// <param name="left">The left signal at an instant in seconds, between −1 and 1</param>
    /// <param name="right">The right signal</param>
    /// <returns>The bytes, one per channel in turn</returns>
    private static byte[] Dsd(uint rate, int bits, Func<double, double> left, Func<double, double> right)
    {
        byte[] bytes = new byte[bits / 4];
        double[] integrators = new double[2];
        Func<double, double>[] signals = [left, right];
        for (int bit = 0; bit < bits; bit++)
        {
            for (int channel = 0; channel < 2; channel++)
            {
                double input = signals[channel](bit / (double)rate);
                bool one = integrators[channel] >= 0;
                integrators[channel] += input - (one ? 1 : -1);
                if (one)
                    bytes[bit / 8 * 2 + channel] |= (byte)(0x80 >> (bit % 8));
            }
        }
        return bytes;
    }

    #endregion
}
