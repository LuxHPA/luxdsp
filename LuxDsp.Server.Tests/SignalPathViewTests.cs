using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Ui.Localization;
using LuxDsp.Ui.Services;
using LuxHPA.Api;
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The description of a signal path in the dialog of a player: its rows, chips, details and route
/// </summary>
public sealed class SignalPathViewTests
{
    #region Public methods

    /// <summary>
    /// A PCM path with every step of a Vulkan chain, live values and the buffer of the player
    /// </summary>
    [Fact]
    public void DescribesAVulkanChainWithLiveValues()
    {
        List<SignalStep> steps =
        [
            Step(StepKind.Source, @"{""container"":""flac""}", Pcm(44100, PcmSampleType.SignedInteger, 16)),
            Step(StepKind.Decode, @"{}", Pcm(44100, PcmSampleType.SignedInteger, 24), "-t", "flac", "in.flac"),
            Step(StepKind.Resample, @"{""rate_hz"":96000,""quality"":""very_high"",""phase"":""linear""}", Pcm(96000, PcmSampleType.Float, 32)),
            Step(StepKind.Headroom, @"{""gain_db"":-3.5,""automatic"":true}", Pcm(96000, PcmSampleType.Float, 32)),
            Step(StepKind.Equalizer, @"{""name"":""Bass"",""shape"":""low_shelf"",""frequency_hz"":100,""q"":0.707,""gain_db"":4,""channels"":""all""}", Pcm(96000, PcmSampleType.Float, 32)),
            Step(StepKind.Fir, @"{""name"":""FIR"",""impulse_name"":""room.wav"",""taps"":65536,""variant_rate_hz"":96000,""peak_offset_samples"":120,""routes"":2}", Pcm(96000, PcmSampleType.Float, 32)),
            Step(StepKind.Gain, @"{""gain_db"":-1,""channels"":[1,2]}", Pcm(96000, PcmSampleType.Float, 32)),
            Step(StepKind.Delay, @"{""name"":""Right"",""delay_ms"":1.25,""channels"":[2,3]}", Pcm(96000, PcmSampleType.Float, 32)),
            Step(StepKind.Crossfeed, @"{""preset"":""bs2b"",""cutoff_hz"":700,""feed_db"":-6}", Pcm(96000, PcmSampleType.Float, 32)),
            Step(StepKind.Firfit, @"{""name"":""Curve""}", Pcm(96000, PcmSampleType.Float, 32)),
            Step(StepKind.Align, @"{""delays"":[0,12]}", Pcm(96000, PcmSampleType.Float, 32)),
            Step(StepKind.Pad, @"{""tail_samples"":4096}", Pcm(96000, PcmSampleType.Float, 32)),
            Step(StepKind.Dither, @"{""bits"":24,""dither"":{""kind"":""noise_shaping"",""filter"":""e-weighted""}}", Pcm(96000, PcmSampleType.Float, 32)),
            Step(StepKind.Write, @"{""bits"":24}", Pcm(96000, PcmSampleType.SignedInteger, 32), "-b", "32", "-"),
            Step(StepKind.Transport, @"{}", Pcm(96000, PcmSampleType.SignedInteger, 32)),
            Step(StepKind.Device, @"{""access"":""exclusive"",""format"":{""sample"":""S32_LE"",""device_rate_hz"":96000},""delay_us"":1500,""device"":""hw:0""}", Pcm(96000, PcmSampleType.SignedInteger, 32)),
            Step(StepKind.Volume, @"{""control"":""hardware"",""device"":{""unit"":""decibels"",""left_centi_db"":-1250,""right_centi_db"":-1250}}", Pcm(96000, PcmSampleType.SignedInteger, 32)),
        ];
        SignalLive live = new SignalLive(new BufferView(1500, 4000), 120, new ChainLive(true, 3.25, 12, 13), []);
        SignalPathPresence path = new SignalPathPresence(steps, new LatencyPresence(4096, 96000, 42.67), "hash", new StepRange(1, 14), new EngineBackend.Vulkan(VulkanProfile.Precise), false, live);
        PlaybackPresence playback = Playback(new AudioFormat.Pcm(PcmSampleType.SignedInteger, 32, 32, Endianness.Little, 96000, 2), 48000, 96000, 2);

        Assert.Equal(
            @"clipping=True underruns=2
route=FLAC 44.1 kHz 16-bit → PCM 96 kHz 32-bit
[0] Source | Source | FLAC · 44.1 kHz · 16-bit · 2 ch | problem=False
  chip Buffer 1.5 s danger=False pulse=False
  fact Container = flac
  fact Buffer = 1.5 s of 4 s
[chain] Gpu | SoX · Vulkan · precise |  | problem=False
  chip Running danger=False pulse=True
  chip 3.3× danger=False pulse=False
  fact FIR latency = 42.7 ms · 4,096 samples @ 96 kHz
  code sox -b 32 -
    [1] Decode | Decode | 44.1 kHz · 24-bit | problem=False
      code sox -t flac in.flac
    [2] Resample | Sample rate | 44.1 kHz → 96 kHz | problem=False
      fact Quality = Very high (175 dB)
      fact Phase = Linear
    [3] Headroom | Headroom | −3.5 dB · Auto | problem=False
    [4] Filter | Equalizer · Bass | Low shelf 100 Hz · Q 0.707 · +4 dB | problem=False
      fact Shape = Low shelf
      fact Frequency = 100 Hz
      fact Q = 0.707
      fact Gain = +4 dB
      fact Channels = All
    [5] Filter | FIR convolution · FIR | room.wav · 65,536 taps | problem=False
      fact Variant = 96 kHz
      fact Length = 65,536 taps
      fact Peak offset = 120 samples
      fact Paths = 2
    [6] Headroom | Gain | −1 dB · L, R | problem=False
    [7] Filter | Delay · Right | 1.25 ms · R, 3 | problem=False
    [8] Filter | Crossfeed | bs2b · 700 Hz · −6 dB | problem=False
      fact Preset = bs2b
      fact Cutoff = 700 Hz
      fact Level = −6 dB
    [9] Filter | Equalizer curve · Curve | 96 kHz · 32-bit float | problem=False
    [10] Filter | Channel alignment | 0 · 12 | problem=False
    [11] Filter | Silence tail | 4,096 samples | problem=False
    [12] Quantize | Dither | 24-bit · Noise shaping e-weighted | problem=False
    [13] Quantize | Output write | PCM · 96 kHz · 32-bit in 24 | problem=True
      chip Clip ≈ 12 danger=True pulse=False
[14] Transport | Server → player | PCM · 96 kHz · 32-bit | problem=False
  chip Queue 120 ms danger=False pulse=False
[15] Device | Device | hw:0 | problem=True
  chip Buffer 0.5 s danger=False pulse=False
  chip Underruns 2 danger=True pulse=False
  fact Access = Exclusive
  fact Samples = S32_LE
  fact Hardware rate = 96 kHz
  fact Delay = 1.5 ms
  fact Buffer = 0.5 s of 1 s
[16] Volume | Volume | Hardware · −12.5 dB | problem=False
",
            Describe(path, playback));
    }

    /// <summary>
    /// A DSD path without a chain: the modulator, the steps of the volume and a device named by its backend
    /// </summary>
    [Fact]
    public void DescribesADsdPathWithoutAChain()
    {
        List<SignalStep> steps =
        [
            Step(StepKind.Source, @"{""container"":""dsf""}", new StepFormat.Dsd(2822400, 2)),
            Step(StepKind.Headroom, @"{""gain_db"":0}", Pcm(352800, PcmSampleType.Float, 64)),
            Step(StepKind.Equalizer, @"{""name"":""eq"",""shape"":""notch"",""frequency_hz"":""50"",""q"":4,""channels"":[1]}", Pcm(352800, PcmSampleType.Float, 64)),
            Step(StepKind.Modulate, @"{""kind"":""sdm_vulkan"",""trellis"":{""order"":7,""paths"":16,""latency"":32}}", new StepFormat.Dsd(5644800, 2)),
            Step(StepKind.Modulate, @"{""kind"":""sdm"",""filter"":""default""}", new StepFormat.Dsd(5644800, 2)),
            Step(StepKind.Modulate, @"{""kind"":""sdm"",""filter"":""clans-8""}", new StepFormat.Dsd(5644800, 2)),
            Step(StepKind.Dither, @"{""bits"":16,""dither"":{""kind"":""tpdf""}}", Pcm(352800, PcmSampleType.SignedInteger, 16)),
            Step(StepKind.Dither, @"{""bits"":16,""dither"":{""kind"":""sloped_tpdf""}}", Pcm(352800, PcmSampleType.SignedInteger, 16)),
            Step(StepKind.Dither, @"{""bits"":16}", Pcm(352800, PcmSampleType.SignedInteger, 16)),
            Step(StepKind.Write, @"{}", new StepFormat.Dsd(5644800, 2)),
            Step(StepKind.Transport, @"{}", new StepFormat.Dsd(5644800, 2)),
            Step(StepKind.Device, @"{""access"":""shared"",""backend"":""alsa"",""device"":""-""}", new StepFormat.Dsd(5644800, 2)),
            Step(StepKind.Volume, @"{""control"":""hardware"",""device"":{""unit"":""steps"",""left"":40,""right"":42,""minimum"":0,""maximum"":100,""muted"":true}}", new StepFormat.Dsd(5644800, 2)),
            Step(StepKind.Volume, @"{""control"":""hardware"",""device"":{""unit"":""steps"",""left"":40,""right"":40,""minimum"":0,""maximum"":100}}", new StepFormat.Dsd(5644800, 2)),
            Step(StepKind.Volume, @"{""control"":""hardware"",""player_silence"":true}", new StepFormat.Dsd(5644800, 2)),
            Step(StepKind.Volume, @"{""control"":""software"",""gain_db"":-20.5}", new StepFormat.Dsd(5644800, 2)),
            Step(StepKind.Volume, @"{""control"":""software"",""left_q16_16"":0,""right_q16_16"":0}", new StepFormat.Dsd(5644800, 2)),
            Step(StepKind.Volume, @"{""control"":""hardware"",""device"":{""unit"":""decibels"",""left_centi_db"":-300}}", new StepFormat.Dsd(5644800, 2)),
        ];
        SignalPathPresence path = new SignalPathPresence(steps, null, "hash", new StepRange(0, 0), new EngineBackend.Cpu(), true, null);
        PlaybackPresence playback = Playback(new AudioFormat.Dsd(DsdPacking.Raw, DsdLayout.Interleaved, 5644800, 2, DsdBitOrder.MsbFirst), 1000, null, 0);

        Assert.Equal(
            @"clipping=False underruns=0
route=DSF DSD64 2.8 MHz → DSD DSD128 5.6 MHz
[0] Source | Source | DSF · DSD64 · 2.8 MHz · 2 ch | problem=False
  fact Container = dsf
[1] Headroom | Headroom | 0 dB | problem=False
[2] Filter | Equalizer · eq | Notch 50 Hz · Q 4 | problem=False
  fact Shape = Notch
  fact Frequency = 50 Hz
  fact Q = 4
  fact Channels = L
[3] Modulate | DSD modulator | SDM Vulkan, MASH-2 (GPU) · DSD128 | problem=False
  fact Trellis = Order 7 · 16 paths · latency 32
[4] Modulate | DSD modulator | SDM · DSD128 | problem=False
[5] Modulate | DSD modulator | clans-8 · DSD128 | problem=False
[6] Quantize | Dither | 16-bit · TPDF | problem=False
[7] Quantize | Dither | 16-bit · Sloped TPDF | problem=False
[8] Quantize | Dither | 16-bit · None | problem=False
[9] Quantize | Output write | DSD · DSD128 · 5.6 MHz | problem=False
[10] Transport | Server → player | DSD · DSD128 · 5.6 MHz | problem=False
[11] Device | Device | alsa | problem=False
  chip Underruns 0 danger=False pulse=False
  fact Access = Shared
  fact Delay = Not declared
[12] Volume | Volume | Hardware · L 40 · R 42 · Muted | problem=False
[13] Volume | Volume | Hardware · Step 40 of 0–100 | problem=False
[14] Volume | Volume | Hardware · Player silence | problem=False
[15] Volume | Volume | Software · −20.5 dB | problem=False
[16] Volume | Volume | Software · Muted | problem=False
[17] Volume | Volume | Hardware · L −3 dB · R −∞ dB | problem=False
",
            Describe(path, playback));
    }

    /// <summary>
    /// The clipping of the steps: the exact counts, else the running total of a CPU chain or its unknown value
    /// </summary>
    [Fact]
    public void ReportsTheClippingOfTheSteps()
    {
        List<SignalStep> steps =
        [
            Step(StepKind.Source, @"{""container"":""wav""}", Pcm(48000, PcmSampleType.SignedInteger, 24)),
            Step(StepKind.Decode, @"{}", Pcm(48000, PcmSampleType.Float, 32), "-t", "wav", "-"),
            Step(StepKind.Gain, @"{""gain_db"":6,""channels"":""all""}", Pcm(48000, PcmSampleType.Float, 32)),
            Step(StepKind.Write, @"{""bits"":24}", Pcm(48000, PcmSampleType.SignedInteger, 24), "-b", "24", "-"),
            Step(StepKind.Transport, @"{}", Pcm(48000, PcmSampleType.SignedInteger, 24)),
            Step(StepKind.Device, @"{}", Pcm(48000, PcmSampleType.SignedInteger, 24)),
        ];
        StringBuilder text = new StringBuilder();
        SignalLive[] lives =
        [
            new SignalLive(new BufferView(0, 0), 5.5, new ChainLive(false, 0.5, 0, 3), [new StepClip(2, 3), new StepClip(3, 0)]),
            new SignalLive(new BufferView(0, 0), 5.5, new ChainLive(true, 12, null, 3), []),
            new SignalLive(new BufferView(0, 0), 5.5, new ChainLive(false, null, 7, 3), []),
            new SignalLive(new BufferView(0, 0), 5.5, null, []),
        ];
        foreach (SignalLive live in lives)
        {
            SignalPathPresence path = new SignalPathPresence(steps, null, "hash", new StepRange(1, 4), new EngineBackend.Cpu(), false, live);
            text.Append(Describe(path, null)).Append("---\n");
        }

        Assert.Equal(
            @"clipping=True underruns=0
route=WAV 48 kHz 24-bit → PCM 48 kHz 24-bit
[0] Source | Source | WAV · 48 kHz · 24-bit · 2 ch | problem=False
  chip Buffer 0 s danger=False pulse=False
  fact Container = wav
  fact Buffer = 0 s of 0 s
[chain] Cpu | SoX · CPU |  | problem=False
  chip Finished danger=False pulse=False
  chip 0.5× danger=False pulse=False
  code sox -b 24 -
    [1] Decode | Decode | 48 kHz · 32-bit float | problem=False
      code sox -t wav -
    [2] Headroom | Gain | +6 dB · All | problem=True
      chip Clip 3 danger=True pulse=False
    [3] Quantize | Output write | PCM · 48 kHz · 24-bit | problem=True
      chip Clip 0 danger=True pulse=False
[4] Transport | Server → player | PCM · 48 kHz · 24-bit | problem=False
  chip Queue 6 ms danger=False pulse=False
[5] Device | Device |  | problem=False
  fact Access = —
  fact Delay = Not declared
---
clipping=False underruns=0
route=WAV 48 kHz 24-bit → PCM 48 kHz 24-bit
[0] Source | Source | WAV · 48 kHz · 24-bit · 2 ch | problem=False
  chip Buffer 0 s danger=False pulse=False
  fact Container = wav
  fact Buffer = 0 s of 0 s
[chain] Cpu | SoX · CPU |  | problem=False
  chip Running danger=False pulse=True
  chip 12× danger=False pulse=False
  code sox -b 24 -
    [1] Decode | Decode | 48 kHz · 32-bit float | problem=False
      code sox -t wav -
    [2] Headroom | Gain | +6 dB · All | problem=False
    [3] Quantize | Output write | PCM · 48 kHz · 24-bit | problem=False
      chip Clip — danger=False pulse=False
[4] Transport | Server → player | PCM · 48 kHz · 24-bit | problem=False
  chip Queue 6 ms danger=False pulse=False
[5] Device | Device |  | problem=False
  fact Access = —
  fact Delay = Not declared
---
clipping=False underruns=0
route=WAV 48 kHz 24-bit → PCM 48 kHz 24-bit
[0] Source | Source | WAV · 48 kHz · 24-bit · 2 ch | problem=False
  chip Buffer 0 s danger=False pulse=False
  fact Container = wav
  fact Buffer = 0 s of 0 s
[chain] Cpu | SoX · CPU |  | problem=False
  chip Finished danger=False pulse=False
  code sox -b 24 -
    [1] Decode | Decode | 48 kHz · 32-bit float | problem=False
      code sox -t wav -
    [2] Headroom | Gain | +6 dB · All | problem=False
    [3] Quantize | Output write | PCM · 48 kHz · 24-bit | problem=False
      chip Clip 0 danger=False pulse=False
[4] Transport | Server → player | PCM · 48 kHz · 24-bit | problem=False
  chip Queue 6 ms danger=False pulse=False
[5] Device | Device |  | problem=False
  fact Access = —
  fact Delay = Not declared
---
clipping=False underruns=0
route=WAV 48 kHz 24-bit → PCM 48 kHz 24-bit
[0] Source | Source | WAV · 48 kHz · 24-bit · 2 ch | problem=False
  chip Buffer 0 s danger=False pulse=False
  fact Container = wav
  fact Buffer = 0 s of 0 s
[chain] Cpu | SoX · CPU |  | problem=False
  code sox -b 24 -
    [1] Decode | Decode | 48 kHz · 32-bit float | problem=False
      code sox -t wav -
    [2] Headroom | Gain | +6 dB · All | problem=False
    [3] Quantize | Output write | PCM · 48 kHz · 24-bit | problem=False
[4] Transport | Server → player | PCM · 48 kHz · 24-bit | problem=False
  chip Queue 6 ms danger=False pulse=False
[5] Device | Device |  | problem=False
  fact Access = —
  fact Delay = Not declared
---
",
            text.ToString());
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A step of a path
    /// </summary>
    /// <param name="kind">The kind of the step</param>
    /// <param name="parameters">The parameters as JSON</param>
    /// <param name="output">The format the step writes</param>
    /// <param name="args">The SoX arguments of the step</param>
    /// <returns>The step</returns>
    private static SignalStep Step(StepKind kind, string parameters, StepFormat output, params string[] args)
    {
        return new SignalStep(kind, JsonNode.Parse(parameters)!.AsObject(), [], args, output);
    }

    /// <summary>
    /// A stereo PCM format
    /// </summary>
    /// <param name="rate">The sample rate</param>
    /// <param name="type">The sample type</param>
    /// <param name="bits">The bits of a sample</param>
    /// <returns>The format</returns>
    private static StepFormat Pcm(uint rate, PcmSampleType type, ushort bits)
    {
        return new StepFormat.Pcm(rate, type, bits, 2);
    }

    /// <summary>
    /// The playback of a player
    /// </summary>
    /// <param name="format">The format at the output</param>
    /// <param name="buffered">The units held in the buffer</param>
    /// <param name="capacity">The units the buffer holds at most</param>
    /// <param name="underruns">The underruns</param>
    /// <returns>The playback</returns>
    private static PlaybackPresence Playback(AudioFormat format, ulong buffered, ulong? capacity, ulong underruns)
    {
        WireU64? capacityUnits = capacity is null ? null : new WireU64(capacity.Value);
        return new PlaybackPresence(PlaybackState.Playing, 0, PositionQuality.Measured, format, buffered, capacityUnits, underruns, null, []);
    }

    /// <summary>
    /// The view of a path, one line per row, chip and detail
    /// </summary>
    /// <param name="path">The path</param>
    /// <param name="playback">The playback of the player</param>
    /// <returns>The text of the view</returns>
    private static string Describe(SignalPathPresence path, PlaybackPresence? playback)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        ServiceCollection services = new ServiceCollection();
        services.AddLuxUi();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        using ServiceProvider provider = services.BuildServiceProvider();
        using IServiceScope scope = provider.CreateScope();
        IStringLocalizer<Strings> localizer = scope.ServiceProvider.GetRequiredService<IStringLocalizer<Strings>>();
        Formats formats = scope.ServiceProvider.GetRequiredService<Formats>();

        // The view is internal to the interface: it is read through its public members
        Type viewType = typeof(Formats).Assembly.GetType("LuxDsp.Ui.Components.SignalPathView", true)!;
        object view = viewType.GetMethod("Of", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [localizer, formats, path, playback])!;
        StringBuilder text = new StringBuilder();
        text.Append("clipping=").Append(Value(view, "Clipping")).Append(" underruns=").Append(Value(view, "Underruns")).Append('\n');
        text.Append("route=").Append(Value(view, "Route")).Append('\n');
        foreach (object row in (IEnumerable)Value(view, "Items")!)
            AppendRow(text, row, string.Empty);
        return text.ToString();
    }

    /// <summary>
    /// Writes a row with its chips, details and the rows under it
    /// </summary>
    /// <param name="text">The text being written</param>
    /// <param name="row">The row</param>
    /// <param name="indent">The indentation of the row</param>
    private static void AppendRow(StringBuilder text, object row, string indent)
    {
        text.Append(indent).Append('[').Append(Value(row, "Key")).Append("] ").Append(Value(row, "Icon")).Append(" | ").Append(Value(row, "Title"))
            .Append(" | ").Append(Value(row, "Fact")).Append(" | problem=").Append(Value(row, "Problem")).Append('\n');
        foreach (object chip in (IEnumerable)Value(row, "Chips")!)
            text.Append(indent).Append("  chip ").Append(Value(chip, "Text")).Append(" danger=").Append(Value(chip, "Danger")).Append(" pulse=").Append(Value(chip, "Pulse")).Append('\n');
        foreach (object fact in (IEnumerable)Value(row, "Details")!)
            text.Append(indent).Append("  fact ").Append(Value(fact, "Label")).Append(" = ").Append(Value(fact, "Value")).Append('\n');
        string code = (string)Value(row, "Code")!;
        if (!string.IsNullOrEmpty(code))
            text.Append(indent).Append("  code ").Append(code).Append('\n');
        foreach (object step in (IEnumerable)Value(row, "Steps")!)
            AppendRow(text, step, indent + "    ");
    }

    /// <summary>
    /// The value of a public property
    /// </summary>
    /// <param name="target">The object</param>
    /// <param name="name">The name of the property</param>
    /// <returns>The value</returns>
    private static object? Value(object target, string name)
    {
        return target.GetType().GetProperty(name)!.GetValue(target);
    }

    #endregion
}
