using LuxDsp.Engine;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Profiles;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LuxDsp.Tests;

/// <summary>
/// The profile compiler against fixed impulse fixtures
/// </summary>
public sealed class CompilerTests
{
    #region Constants

    /// <summary>
    /// A two-channel impulse that filters each channel in place
    /// </summary>
    private const string StereoImpulse = "00000000-0000-4000-8000-000000000002";
    /// <summary>
    /// A four-channel impulse that feeds each output from both inputs, with an early peak
    /// </summary>
    private const string MatrixImpulse = "00000000-0000-4000-8000-000000000004";
    /// <summary>
    /// A one-channel impulse on the left channel, with a late peak
    /// </summary>
    private const string LateLeftImpulse = "00000000-0000-4000-8000-000000000001";

    #endregion

    #region Public methods

    /// <summary>
    /// Every equalizer shape compiles to its biquad effect
    /// </summary>
    [Fact]
    public void EveryEqShapeMapsToItsBiquad()
    {
        Assert.Equal(Args("equalizer 1000 0.707q 3"), EqEffects("peak", 1000.0, 0.707, 3.0));
        Assert.Equal(Args("bass 4 105.5 0.7q"), EqEffects("low_shelf", 105.5, 0.7, 4.0));
        Assert.Equal(Args("treble -2.25 8000 0.7q"), EqEffects("high_shelf", 8000.0, 0.7, -2.25));
        Assert.Equal(Args("highpass -2 30 0.707q"), EqEffects("high_pass", 30.0, 0.707, null));
        Assert.Equal(Args("lowpass -2 20000 0.5q"), EqEffects("low_pass", 20000.0, 0.5, null));
        Assert.Equal(Args("bandreject 60 10q"), EqEffects("notch", 60.0, 10.0, null));
        Assert.Equal(Args("allpass 500 1q"), EqEffects("all_pass", 500.0, 1.0, null));
    }

    /// <summary>
    /// A band on one channel selects it, and needs a stereo stream
    /// </summary>
    [Fact]
    public void EqOnOneChannelSelectsIt()
    {
        Assert.Equal(
            Args("equalizer --channels=2 1000 1q -3"),
            Single(Json(@"{""type"": ""eq"", ""channels"": [2], ""shape"": ""peak"", ""frequency_hz"": 1000, ""q"": 1, ""gain_db"": -3}")));
        ProfileDocument document = Document(0.0, Json(@"{""type"": ""eq"", ""channels"": [1], ""shape"": ""peak"", ""frequency_hz"": 1000, ""q"": 1, ""gain_db"": -3}"));
        Assert.Equal("invalid_profile", ErrorCode(document, 48_000, 4));
    }

    /// <summary>
    /// A gain on every channel is a gain, on part of them a remix
    /// </summary>
    [Fact]
    public void GainIsGlobalOrPerChannel()
    {
        Assert.Equal(Args("gain -6"), Single(Json(@"{""type"": ""gain"", ""channels"": ""all"", ""gain_db"": -6}")));
        Assert.Equal(Args("remix -m 1p-1.5 2"), Single(Json(@"{""type"": ""gain"", ""channels"": [1], ""gain_db"": -1.5}")));
        Assert.Equal(Args("gain 2"), Single(Json(@"{""type"": ""gain"", ""channels"": [1, 2], ""gain_db"": 2}")));
    }

    /// <summary>
    /// A delay has one position in seconds per channel
    /// </summary>
    [Fact]
    public void DelayIsPerChannelInSeconds()
    {
        Assert.Equal(Args("delay 0 0.00125"), Single(Json(@"{""type"": ""delay"", ""channels"": [2], ""delay_ms"": 1.25}")));
        Assert.Equal(Args("delay 0.01 0.01"), Single(Json(@"{""type"": ""delay"", ""channels"": ""all"", ""delay_ms"": 10}")));
    }

    /// <summary>
    /// A bypassed element has no effects
    /// </summary>
    [Fact]
    public void BypassedElementsHaveNoEffects()
    {
        CompiledChain chain = Compile(Document(
            0.0,
            Json(@"{""type"": ""crossfeed"", ""preset"": ""bauer"", ""cutoff_hz"": 700, ""feed_db"": 4.5, ""bypass"": true}"),
            Json(@"{""type"": ""gain"", ""channels"": ""all"", ""gain_db"": -6, ""bypass"": true}")));
        Assert.Equal([[], []], chain.Stages.Select(stage => stage.Effects));
    }

    /// <summary>
    /// A crossfeed takes its cutoff and feed, whatever the preset
    /// </summary>
    [Fact]
    public void CrossfeedTakesCutoffAndFeed()
    {
        Assert.Equal(Args("crossfeed 650 9.5"), Single(Json(@"{""type"": ""crossfeed"", ""preset"": ""meier"", ""cutoff_hz"": 650, ""feed_db"": 9.5}")));
        Assert.Equal(Args("crossfeed 1234 1.5"), Single(Json(@"{""type"": ""crossfeed"", ""preset"": ""custom"", ""cutoff_hz"": 1234, ""feed_db"": 1.5}")));
    }

    /// <summary>
    /// The validation refuses a crossfeed out of range or with an unknown preset
    /// </summary>
    [Fact]
    public void CrossfeedValidationChecksRangesAndPresets()
    {
        Assert.Equal("invalid_profile", RejectedCrossfeed(CustomCrossfeed(299.0, 4.5)));
        Assert.Equal("invalid_profile", RejectedCrossfeed(CustomCrossfeed(2001.0, 4.5)));
        Assert.Equal("invalid_profile", RejectedCrossfeed(CustomCrossfeed(700.0, 0.5)));
        Assert.Equal("invalid_profile", RejectedCrossfeed(CustomCrossfeed(700.0, 15.5)));
        Assert.Equal("invalid_profile", RejectedCrossfeed("\"type\": \"crossfeed\", \"preset\": \"chu_moy\", \"cutoff_hz\": 700, \"feed_db\": 4.5"));
    }

    /// <summary>
    /// A crossfeed needs a stereo stream
    /// </summary>
    [Fact]
    public void CrossfeedRequiresAStereoStream()
    {
        ProfileDocument document = Document(0.0, Json(@"{""type"": ""crossfeed"", ""preset"": ""bauer"", ""cutoff_hz"": 700, ""feed_db"": 4.5}"));
        Assert.Equal("invalid_profile", ErrorCode(document, 48_000, 4));
    }

    /// <summary>
    /// A crossfeed first aligns the channels a late FIR peak delayed
    /// </summary>
    [Fact]
    public void ChannelsAlignBeforeACrossfeed()
    {
        CompiledChain chain = Compile(Document(
            0.0,
            Json($@"{{""type"": ""fir"", ""impulse_id"": ""{LateLeftImpulse}""}}"),
            Json(@"{""type"": ""crossfeed"", ""preset"": ""bauer"", ""cutoff_hz"": 700, ""feed_db"": 4.5}")));
        IEnumerable<string> roles = chain.Stages.Select(stage => stage.Role switch
        {
            StageRole.Pad => "pad",
            StageRole.Headroom => "headroom",
            StageRole.Align => "align",
            StageRole.Of fir when fir.Element is FirElement => "fir",
            StageRole.Of crossfeed when crossfeed.Element is CrossfeedElement => "crossfeed",
            _ => "other",
        });
        Assert.Equal(["pad", "fir", "align", "crossfeed"], roles);
        Assert.Equal(Args("delay 0s 5s"), chain.Stages[2].Effects);
        Assert.Equal(5UL, chain.LatencySamples);
    }

    /// <summary>
    /// The headroom is the first stage, after the padding when it is computed
    /// </summary>
    [Fact]
    public void HeadroomComesFirst()
    {
        CompiledChain chain = Compile(Document(-3.5, Json(@"{""type"": ""gain"", ""channels"": ""all"", ""gain_db"": 1}")));
        Assert.Null(chain.Stages[0].ElementId);
        Assert.Equal("gain -3.5 gain 1", string.Join(' ', chain.EffectArgs()));

        // An automatic headroom leaves the manual value out; the computed one goes after the padding
        ProfileDocument automatic = Document(-3.5, Json($@"{{""type"": ""fir"", ""impulse_id"": ""{StereoImpulse}""}}")) with { AutoHeadroom = true };
        chain = Compile(automatic);
        Assert.True(chain.AutoHeadroom);
        Assert.DoesNotContain("-3.5", chain.EffectArgs());
        chain.AddHeadroom(-6.03, true);
        Assert.IsType<StageRole.Pad>(chain.Stages[0].Role);
        Assert.True(chain.Stages[1].Role is StageRole.Headroom headroom && headroom.Automatic);
        Assert.Equal(Args("gain -6.03"), chain.Stages[1].Effects);
    }

    /// <summary>
    /// A two-channel impulse filters each channel in place
    /// </summary>
    [Fact]
    public void FirWithTwoChannelImpulseFiltersEachChannel()
    {
        CompiledChain chain = Compile(Document(0.0, Json($@"{{""type"": ""fir"", ""impulse_id"": ""{StereoImpulse}""}}")));
        // Silence past the end lets out the taps past the centre
        Assert.Equal(Args("pad 0 4s"), chain.Stages[0].Effects);
        Stage stage = chain.Stages[1];
        // Each channel keeps to itself: the channels are filtered in place
        Assert.Equal(Args($"fir {FirFile(StereoImpulse, 1, 1)} {FirFile(StereoImpulse, 2, 2)}"), stage.Effects);
        Assert.Equal(48_000u, stage.Fir!.SampleRateHz);
        Assert.Equal(0L, stage.Fir.PeakOffsetSamples);
        Assert.Equal(2, stage.Fir.Routes.Count);
        Assert.Equal(2, stage.Kernels.Count);
    }

    /// <summary>
    /// An equalizer curve compiles to firfit and pads its taps past the centre
    /// </summary>
    [Fact]
    public void EqualizerCurveFiltersEveryChannelAndLetsItsTapsOut()
    {
        CompiledChain chain = Compile(Document(
            0.0,
            Json(@"{""type"": ""firfit"", ""knots"": [{""frequency_hz"": 20, ""gain_db"": 0}, {""frequency_hz"": 1000.5, ""gain_db"": -3.25}]}")));
        // `firfit` compensates the delay of its 2047 taps; the 1023 past the centre need silence past the end
        Assert.Equal(Args("pad 0 1023s"), chain.Stages[0].Effects);
        Assert.Equal(Args("firfit 20 0 1000.5 -3.25"), chain.Stages[1].Effects);
        Assert.Equal(0UL, chain.LatencySamples);
        Assert.Equal(2047UL, chain.SettlingSamples());
        JsonObject unordered = Json(@"{""type"": ""firfit"", ""knots"": [{""frequency_hz"": 1000, ""gain_db"": 0}, {""frequency_hz"": 1000, ""gain_db"": -3}]}");
        Assert.Equal("invalid_profile", Assert.Throws<EngineError>(() => Document(0.0, unordered)).Code);
        Assert.Equal("invalid_profile", Assert.Throws<EngineError>(() => Document(0.0, Json(@"{""type"": ""firfit"", ""knots"": []}"))).Code);
    }

    /// <summary>
    /// A refused value carries the parameters of its text
    /// </summary>
    [Fact]
    public void ARefusedValueCarriesTheParametersOfItsText()
    {
        EngineError refused = Assert.Throws<EngineError>(() => Document(0.0, Json(@"{""type"": ""eq"", ""channels"": ""all"", ""shape"": ""peak"", ""frequency_hz"": 5, ""q"": 1, ""gain_db"": 0}")));
        Assert.Equal("invalid_profile", refused.Code);
        Assert.Equal("invalid_profile", refused.Message);
        Assert.Equal(
            new Dictionary<string, string> { ["reason"] = "out_of_range", ["element"] = "e0", ["field"] = "frequency_hz", ["min"] = "10", ["max"] = "96000" },
            refused.Parameters);
        EngineError unordered = Assert.Throws<EngineError>(() => Document(0.0, Json(@"{""type"": ""firfit"", ""knots"": [{""frequency_hz"": 1000, ""gain_db"": 0}, {""frequency_hz"": 1000, ""gain_db"": -3}]}")));
        Assert.Equal(new Dictionary<string, string> { ["reason"] = "knots_not_increasing", ["element"] = "e0" }, unordered.Parameters);
    }

    /// <summary>
    /// A biquad takes its coefficients as given and refuses unstable ones
    /// </summary>
    [Fact]
    public void BiquadTakesItsCoefficientsAsGiven()
    {
        const string biquad = @"{""type"": ""biquad"", ""channels"": [2], ""b0"": 0.5, ""b1"": 1e-7, ""b2"": -0.25, ""a0"": 2, ""a1"": -0.6, ""a2"": 0.2}";
        Assert.Equal(Args("biquad --channels=2 0.5 1E-07 -0.25 2 -0.6 0.2"), Single(Json(biquad)));
        ProfileDocument document = Document(0.0, Json(biquad));
        string json = JsonSerializer.Serialize(document, EngineJsonContext.Relaxed.ProfileDocument);
        Assert.Equal(json, JsonSerializer.Serialize(
            JsonSerializer.Deserialize(json, EngineJsonContext.Relaxed.ProfileDocument)!,
            EngineJsonContext.Relaxed.ProfileDocument));
        Assert.Contains("\"type\":\"biquad\",\"channels\":[2],\"b0\":0.5", json);
        // Poles outside the unit circle, or no output coefficient, are refused
        JsonObject unstable = Json(@"{""type"": ""biquad"", ""channels"": ""all"", ""b0"": 1, ""b1"": 0, ""b2"": 0, ""a0"": 1, ""a1"": -2.5, ""a2"": 2}");
        Assert.Equal("invalid_profile", Assert.Throws<EngineError>(() => Document(0.0, unstable)).Code);
        JsonObject noOutput = Json(@"{""type"": ""biquad"", ""channels"": ""all"", ""b0"": 1, ""b1"": 0, ""b2"": 0, ""a0"": 0, ""a1"": 0, ""a2"": 0}");
        Assert.Equal("invalid_profile", Assert.Throws<EngineError>(() => Document(0.0, noOutput)).Code);
    }

    /// <summary>
    /// A four-channel impulse splits, delays, filters and sums the matrix
    /// </summary>
    [Fact]
    public void FirWithFourChannelImpulseSumsTheMatrix()
    {
        CompiledChain chain = Compile(Document(0.0, Json($@"{{""type"": ""fir"", ""impulse_id"": ""{MatrixImpulse}""}}")));
        // Silence past the end lets out the taps past the centre
        Assert.Equal(Args("pad 0 4s"), chain.Stages[0].Effects);
        Stage stage = chain.Stages[1];
        Assert.Equal(
            Args("remix -m 1 2 1 2", "delay 3s 3s 3s 3s", $"fir {FirFile(MatrixImpulse, 1, 1)} {FirFile(MatrixImpulse, 2, 3)} {FirFile(MatrixImpulse, 3, 2)} {FirFile(MatrixImpulse, 4, 4)}", "remix -m 1,2 3,4"),
            stage.Effects);
        Assert.Equal(-3L, stage.Fir!.PeakOffsetSamples);
    }

    /// <summary>
    /// A FIR needs a variant of its impulse at the working rate
    /// </summary>
    [Fact]
    public void FirNeedsAVariantAtTheWorkingRate()
    {
        ProfileDocument document = Document(0.0, Json($@"{{""type"": ""fir"", ""impulse_id"": ""{StereoImpulse}""}}"));
        Assert.Equal("fir_variant_missing", ErrorCode(document, 44_100, 2));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The route from <paramref name="input"/> to <paramref name="output"/>
    /// </summary>
    private static ChannelRole Route(ushort input, ushort output) => new ChannelRole.Route(input, output);

    /// <summary>
    /// A resolver of the fixture impulses, each with an 8-tap variant at 48 kHz
    /// </summary>
    private static ImpulseResolver Resolver()
    {
        ImpulseResolver resolver = new ImpulseResolver();
        ImpulseFixture[] fixtures =
        [
            new ImpulseFixture(StereoImpulse, [Route(1, 1), Route(2, 2)], 0),
            new ImpulseFixture(MatrixImpulse, [Route(1, 1), Route(1, 2), Route(2, 1), Route(2, 2)], -3),
            new ImpulseFixture(LateLeftImpulse, [Route(1, 1)], 5),
        ];
        foreach (ImpulseFixture fixture in fixtures)
        {
            List<string> paths = Enumerable.Range(1, fixture.Map.Length).Select(channel => $"{fixture.Id}-{channel}.f64").ToList();
            resolver.Entries[fixture.Id] = new ResolvedImpulse(
                fixture.Id,
                fixture.Id,
                fixture.Map,
                new SortedDictionary<uint, ResolvedVariant> { [48_000] = new ResolvedVariant(new string('0', 64), fixture.PeakOffset, 8, paths) });
        }
        return resolver;
    }

    /// <summary>
    /// A validated stereo document of <paramref name="elements"/>, each given an id, a name and no bypass
    /// </summary>
    private static ProfileDocument Document(double headroomDb, params JsonObject[] elements)
    {
        JsonArray array = new JsonArray();
        for (int index = 0; index < elements.Length; index++)
        {
            JsonObject element = elements[index];
            element["id"] = $"e{index}";
            element["name"] = $"Element {index}";
            element["bypass"] ??= false;
            array.Add(element);
        }
        return Parse(new JsonObject
        {
            ["format"] = "luxhpa-dsp-profile",
            ["version"] = 1,
            ["name"] = "Test",
            ["auto_headroom"] = false,
            ["headroom_db"] = headroomDb,
            ["elements"] = array,
        }).Validate(2);
    }

    /// <summary>
    /// The document of <paramref name="json"/>, not validated
    /// </summary>
    private static ProfileDocument Parse(JsonObject json) =>
        JsonSerializer.Deserialize(json.ToJsonString(), EngineJsonContext.Relaxed.ProfileDocument)!;

    /// <summary>
    /// The stereo chain of <paramref name="document"/> at 48 kHz
    /// </summary>
    private static CompiledChain Compile(ProfileDocument document) => Compiler.Compile(document, 48_000, 2, Resolver());

    /// <summary>
    /// The effects of a document with only <paramref name="element"/>
    /// </summary>
    private static List<List<string>> Single(JsonObject element) => Compile(Document(0.0, element)).Stages[0].Effects;

    /// <summary>
    /// The effects written as space-separated arguments
    /// </summary>
    private static List<List<string>> Args(params string[] effects) => effects.Select(effect => effect.Split(' ').ToList()).ToList();

    /// <summary>
    /// The code of the error compiling <paramref name="document"/> for the stream
    /// </summary>
    private static string ErrorCode(ProfileDocument document, uint rate, ushort channels) =>
        Assert.Throws<EngineError>(() => Compiler.Compile(document, rate, channels, Resolver())).Code;

    /// <summary>
    /// The object of <paramref name="json"/>
    /// </summary>
    private static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();

    /// <summary>
    /// The effects of an equalizer band on every channel
    /// </summary>
    private static List<List<string>> EqEffects(string shape, double frequency, double q, double? gain)
    {
        JsonObject element = new JsonObject
        {
            ["type"] = "eq",
            ["channels"] = "all",
            ["shape"] = shape,
            ["frequency_hz"] = frequency,
            ["q"] = q,
        };
        if (gain is double value)
            element["gain_db"] = value;
        return Single(element);
    }

    /// <summary>
    /// The code of the error validating a document with the crossfeed members <paramref name="element"/>
    /// </summary>
    private static string RejectedCrossfeed(string element)
    {
        ProfileDocument document = Parse(Json(
            @"{""format"": ""luxhpa-dsp-profile"", ""version"": 1, ""name"": ""Test"", ""auto_headroom"": false, ""headroom_db"": 0, "
            + $@"""elements"": [{{""id"": ""x"", ""name"": """", ""bypass"": false, {element}}}]}}"));
        return Assert.Throws<EngineError>(() => document.Validate(2)).Code;
    }

    /// <summary>
    /// The members of a custom crossfeed
    /// </summary>
    private static string CustomCrossfeed(double cutoff, double feed) =>
        $@"""type"": ""crossfeed"", ""preset"": ""custom"", ""cutoff_hz"": {cutoff}, ""feed_db"": {feed}";

    /// <summary>
    /// The <c>fir</c> argument that filters <paramref name="branch"/> with a channel of <paramref name="impulse"/>
    /// </summary>
    private static string FirFile(string impulse, int branch, int channel) => $"{branch}=impulse:{impulse}@48000#{channel}";

    #endregion

    #region Nested types

    /// <summary>
    /// An impulse of the fixture resolver
    /// </summary>
    /// <param name="Id">The id and name of the impulse</param>
    /// <param name="Map">The route of each file channel</param>
    /// <param name="PeakOffset">The peak offset of its variant, in samples</param>
    private sealed record ImpulseFixture(string Id, ChannelRole[] Map, long PeakOffset);

    #endregion
}
