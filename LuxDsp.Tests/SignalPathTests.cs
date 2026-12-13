using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.SignalPath;
using LuxHPA.Protocol.Messages;
using System.Text.Json.Nodes;

namespace LuxDsp.Tests;

/// <summary>
/// The player segment of the signal path, and the steps the clipped counts of SoX go to
/// </summary>
public sealed class SignalPathTests
{
    #region Public methods

    /// <summary>
    /// The output goes to the write step, the input to the first step of the chain
    /// </summary>
    [Fact]
    public void OutputAndInputGoToTheEndsOfTheChain()
    {
        List<SignalStep> steps = Steps(["source"], ["rate"], ["gain"], ["write"]);
        List<StepClip> clips = SignalPaths.ClipSteps(steps, 1, 4, [new Clip(new ClipSource.Output(), 5), new Clip(new ClipSource.Input(), 2)]);
        Assert.Equal([new StepClip(3, 5), new StepClip(1, 2)], clips);
    }

    /// <summary>
    /// An effect goes to the first step after the one of the previous count that runs it, starting again from the
    /// start of the chain when none follows
    /// </summary>
    [Fact]
    public void EffectsGoToTheStepsThatRunThemInOrder()
    {
        List<SignalStep> steps = Steps(["source"], ["gain"], ["equalizer"], ["gain"], ["write"]);
        List<Clip> counts =
        [
            new Clip(new ClipSource.Effect("gain"), 1),
            new Clip(new ClipSource.Effect("gain"), 2),
            new Clip(new ClipSource.Effect("gain"), 4),
            new Clip(new ClipSource.Effect("equalizer"), 8),
        ];
        Assert.Equal([new StepClip(1, 5), new StepClip(3, 2), new StepClip(2, 8)], SignalPaths.ClipSteps(steps, 1, 5, counts));
    }

    /// <summary>
    /// An effect no step runs goes to the write step; zero counts go nowhere
    /// </summary>
    [Fact]
    public void UnknownEffectGoesToTheWriteStep()
    {
        List<SignalStep> steps = Steps(["source"], ["gain"], ["write"]);
        List<Clip> counts = [new Clip(new ClipSource.Effect("dither"), 3), new Clip(new ClipSource.Effect("gain"), 0)];
        Assert.Equal([new StepClip(2, 3)], SignalPaths.ClipSteps(steps, 1, 3, counts));
    }

    /// <summary>
    /// Without a chain the counts go nowhere
    /// </summary>
    [Fact]
    public void EmptyChainTakesNoCounts()
    {
        List<SignalStep> steps = Steps(["source"]);
        List<Clip> counts = [new Clip(new ClipSource.Output(), 1), new Clip(new ClipSource.Input(), 1), new Clip(new ClipSource.Effect("gain"), 1)];
        Assert.Empty(SignalPaths.ClipSteps(steps, 1, 1, counts));
    }

    /// <summary>
    /// The device step carries the valid bits of the device sample and the channels of the transport
    /// </summary>
    /// <param name="sample">The device sample</param>
    /// <param name="bits">The valid bits it carries</param>
    /// <param name="type">Whether its samples are float</param>
    [Theory]
    [InlineData(DeviceSample.S16Le, 16, false)]
    [InlineData(DeviceSample.S16Be, 16, false)]
    [InlineData(DeviceSample.S24PackedLe, 24, false)]
    [InlineData(DeviceSample.S24PackedBe, 24, false)]
    [InlineData(DeviceSample.S24In32Le, 24, false)]
    [InlineData(DeviceSample.S32Le, 32, false)]
    [InlineData(DeviceSample.S32Be, 32, false)]
    [InlineData(DeviceSample.F32Le, 32, true)]
    public void DeviceStepCarriesTheDeviceSample(DeviceSample sample, ushort bits, bool type)
    {
        OutputDevice output = new OutputDevice
        {
            Format = new DeviceFormat.Pcm { SampleRateHz = 96_000, Sample = sample },
            Volume = VolumeControl.Hardware,
        };
        List<SignalStep> steps = SignalPaths.PlayerSteps(Device(), output, null, Transport(6));
        Assert.Equal([StepKind.Device, StepKind.Volume], steps.Select(step => step.Kind));
        StepFormat expected = new StepFormat.Pcm(96_000, type ? PcmSampleType.Float : PcmSampleType.SignedInteger, bits, 6);
        Assert.Equal(expected, steps[0].Output);
        Assert.Equal(expected, steps[1].Output);
    }

    /// <summary>
    /// Software volume comes before the device and carries the gain of the louder channel; a DSD device keeps its bit
    /// rate
    /// </summary>
    [Fact]
    public void SoftwareVolumeComesBeforeTheDevice()
    {
        OutputDevice output = new OutputDevice
        {
            Format = new DeviceFormat.Dsd { Transport = DsdTransport.Dop, BitRateHz = 2_822_400 },
            Volume = VolumeControl.Software,
        };
        AppliedVolume volume = new AppliedVolume(32_768, 65_536, null, false);
        List<SignalStep> steps = SignalPaths.PlayerSteps(Device(), output, volume, Transport(2));
        Assert.Equal([StepKind.Volume, StepKind.Device], steps.Select(step => step.Kind));
        Assert.Equal(new StepFormat.Dsd(2_822_400, 2), steps[1].Output);
        Assert.Equal(0.0, steps[0].Params["gain_db"]!.GetValue<double>());
        Assert.Equal(32_768, steps[0].Params["left_q16_16"]!.GetValue<int>());
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A device that writes to stdout
    /// </summary>
    /// <returns>The device</returns>
    private static DeviceInfo Device() => new DeviceInfo { Backend = OutputBackend.Stdout, Id = "-" };

    /// <summary>
    /// A 32-bit PCM transport at 96 kHz
    /// </summary>
    /// <param name="channels">The channels</param>
    /// <returns>The transport format</returns>
    private static AudioFormat Transport(ushort channels) => new AudioFormat.Pcm
    {
        SampleType = PcmSampleType.SignedInteger,
        ValidBits = 32,
        SlotBits = 32,
        Endianness = Endianness.Little,
        SampleRateHz = 96_000,
        Channels = channels,
    };

    /// <summary>
    /// Steps that each run one effect, named by <paramref name="effects"/>
    /// </summary>
    /// <param name="effects">The effect of each step</param>
    /// <returns>The steps</returns>
    private static List<SignalStep> Steps(params string[][] effects)
    {
        List<SignalStep> steps = new List<SignalStep>();
        foreach (string[] effect in effects)
            steps.Add(new SignalStep(StepKind.Gain, new JsonObject(), [effect], [], StepFormat.Float(48_000)));
        return steps;
    }

    #endregion
}
