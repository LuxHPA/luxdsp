using Xunit.Abstractions;
using LuxDsp.Engine;
using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Profiles;
using LuxDsp.Engine.SignalPath;
using LuxHPA.Protocol.Messages;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LuxDsp.Tests;

/// <summary>
/// The conversion decisions, checks and dialog options
/// </summary>
public sealed class ConversionTests
{
    #region Static fields

    /// <summary>
    /// DSD64 through DSD512
    /// </summary>
    private static readonly uint[] s_dsdRates = [2_822_400, 5_644_800, 11_289_600, 22_579_200];

    #endregion

    #region Fields

    /// <summary>
    /// The test output the cases write their details to
    /// </summary>
    private readonly ITestOutputHelper _output;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the tests with the output of the running test
    /// </summary>
    /// <param name="output">The output of the running test</param>
    public ConversionTests(ITestOutputHelper output)
    {
        this._output = output;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The dialog offers only the choices the capabilities and the backend make valid
    /// </summary>
    [Fact]
    public void OptionsFollowTheDeclaredCapabilities()
    {
        NamedCapabilities[] players =
        [
            new NamedCapabilities("pcm_96_24", Pcm9624()),
            new NamedCapabilities("pcm_and_dsd256", PcmAndDsd256()),
            new NamedCapabilities("family_48", Family48()),
        ];
        foreach (NamedCapabilities player in players)
        {
            ConversionOptions options = Conversions.Options(player.Caps, PlayerConversion.Default, new ChainBackend.Cpu(false));
            this._output.WriteLine($"{player.Name}: {JsonSerializer.Serialize(options, EngineJsonContext.Relaxed.ConversionOptions)}");
        }
        ConversionOptions onlyPcm = Conversions.Options(Pcm9624(), PlayerConversion.Default, new ChainBackend.Cpu(false));
        Assert.True(onlyPcm.Pcm.DsdRates.Count == 0 && onlyPcm.Dsd.Defaults.Dsd is null);
        Assert.Equal(
            ParseSection(PcmSection(@"{""kind"": ""source""}", 96_000, @"{""kind"": ""automatic""}", @"{""kind"": ""none""}")),
            onlyPcm.Pcm.Defaults.Pcm);
        // Gesemann exists at 44.1 and 48 kHz, Lipshitz at 44.1 kHz: a fixed 48 kHz offers the first, not the second
        PlayerConversion fixed48 = PerSource(
            PcmSection(@"{""kind"": ""fixed"", ""hz"": 48000}", null, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""tpdf""}"),
            PcmSection(@"{""kind"": ""family_maximum""}", null, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""tpdf""}"));
        ConversionOptions at48 = Conversions.Options(Pcm9624(), fixed48, new ChainBackend.Cpu(false));
        Assert.Contains(new Dither.NoiseShaping(ShapingFilter.Gesemann), at48.Pcm.Dithers);
        Assert.DoesNotContain(new Dither.NoiseShaping(ShapingFilter.Lipshitz), at48.Pcm.Dithers);
        Assert.Empty(at48.Pcm.RateLimitsHz);
        ConversionOptions sourceRate = Conversions.Options(
            Pcm9624(),
            PerSource(
                PcmSection(@"{""kind"": ""source""}", 96_000, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""tpdf""}"),
                PcmSection(@"{""kind"": ""family_maximum""}", null, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""tpdf""}")),
            new ChainBackend.Cpu(false));
        // At 96 kHz only the A0 to A2 Shibata shapers have a design
        Assert.Equal(
            [
                new Dither.None(),
                new Dither.Tpdf(),
                new Dither.SlopedTpdf(),
                new Dither.NoiseShaping(ShapingFilter.ShibataA0),
                new Dither.NoiseShaping(ShapingFilter.ShibataA1),
                new Dither.NoiseShaping(ShapingFilter.ShibataA2),
            ],
            sourceRate.Pcm.Dithers);
        // Above 24 bits there is no dither to offer
        ConversionOptions wide = Conversions.Options(
            PcmAndDsd256(),
            PerSource(
                PcmSection(@"{""kind"": ""source""}", 384_000, @"{""kind"": ""automatic""}", @"{""kind"": ""none""}"),
                DsdSection(@"{""kind"": ""dac_maximum""}")),
            new ChainBackend.Cpu(false));
        Assert.Empty(wide.Pcm.Dithers);
        Assert.Equal(384_000u, wide.Pcm.RateLimitsHz[0]);
        // The source rate is offered on every player with DSD: above DSD256 it goes down to DSD256
        Assert.Equal(new DsdRate.Source(), wide.Dsd.DsdRates[0]);
        PlayerConversion atSourceRate = PerSource(DsdSection(@"{""kind"": ""dac_maximum""}"), DsdSection(@"{""kind"": ""source""}"));
        DsdRateCase[] dsdRates = [new DsdRateCase(5_644_800, 5_644_800), new DsdRateCase(22_579_200, 11_289_600)];
        foreach (DsdRateCase dsdRate in dsdRates)
        {
            RuntimeChain chain = RuntimeChain.Resolve(null, atSourceRate, new Source.Dsd(dsdRate.SourceHz), PcmAndDsd256(), new ChainBackend.Cpu(false));
            this._output.WriteLine($"DSD {dsdRate.SourceHz} at the source rate: {Args(chain)}");
            Assert.Equal(Dsd(dsdRate.OutputHz), chain.Output);
        }
        // One family: the family maximum of a DSD source has no 44.1 kHz rate to reach
        ConversionOptions oneFamily = Conversions.Options(Family48(), PlayerConversion.Default, new ChainBackend.Cpu(false));
        Assert.DoesNotContain(new PcmRate.FamilyMaximum(), oneFamily.Dsd.Rates);
        Assert.DoesNotContain(new PcmRate.Source(), oneFamily.Pcm.Rates);
        // The device modulator is offered, and holds, only with a Vulkan engine that exposes it
        ChainBackend.Vulkan vulkan = new ChainBackend.Vulkan(VulkanProfile.Precise, true);
        PlayerConversion defaults = PlayerConversion.Default;
        Assert.Equal([ModulatorKind.Sdm], Conversions.Options(PcmAndDsd256(), defaults, new ChainBackend.Cpu(false)).Dsd.Modulators);
        Assert.Equal([ModulatorKind.Sdm, ModulatorKind.SdmVulkan], Conversions.Options(PcmAndDsd256(), defaults, vulkan).Dsd.Modulators);
        ChainBackend.Vulkan withoutModulator = new ChainBackend.Vulkan(VulkanProfile.Precise, false);
        Assert.Equal([ModulatorKind.Sdm], Conversions.Options(PcmAndDsd256(), defaults, withoutModulator).Dsd.Modulators);
        JsonNode deviceSection = JsonNode.Parse(DsdSection(@"{""kind"": ""dac_maximum""}"))!;
        deviceSection["modulator"]!["kind"] = "sdm_vulkan";
        PlayerConversion device = PerSource(DsdSection(@"{""kind"": ""dac_maximum""}"), deviceSection.ToJsonString());
        Assert.Empty(Conversions.Validate(device, PcmAndDsd256(), vulkan));
        Assert.Equal([IssueCode.VulkanRequired], Codes(Conversions.Validate(device, PcmAndDsd256(), new ChainBackend.Cpu(false))));
        RuntimeChain deviceChain = RuntimeChain.Resolve(null, device, new Source.Dsd(5_644_800), PcmAndDsd256(), vulkan);
        Assert.Equal(["sdm-vulkan"], deviceChain.After[deviceChain.After.Count - 1].Effect);
        // The fast profile resamples within its 24 bits: up to `rate -e`, which is also its automatic choice; the other
        // engines choose `rate -v`
        ChainBackend.Vulkan fast = new ChainBackend.Vulkan(VulkanProfile.Fast, true);
        Assert.Equal(
            [Quality.Quick, Quality.Low, Quality.Medium, Quality.Generic, Quality.High, Quality.Extreme],
            Conversions.Options(PcmAndDsd256(), defaults, fast).Pcm.Qualities);
        Assert.Equal(Quality.Float, LastQuality(Conversions.Options(PcmAndDsd256(), defaults, vulkan).Pcm.Qualities));
        Assert.Equal(Quality.Float, LastQuality(Conversions.Options(PcmAndDsd256(), defaults, new ChainBackend.Cpu(false)).Pcm.Qualities));
        // `rate -q` does not filter DSD sources
        Assert.Equal(Quality.Low, Conversions.Options(PcmAndDsd256(), defaults, vulkan).Dsd.Qualities[0]);
        // Only the reference computations reach `rate -z`
        ChainBackend.Vulkan reference = new ChainBackend.Vulkan(VulkanProfile.Reference, true);
        ChainBackend.Cpu cpuReference = new ChainBackend.Cpu(true);
        Assert.Equal(Quality.DoubleDouble, LastQuality(Conversions.Options(PcmAndDsd256(), defaults, reference).Pcm.Qualities));
        Assert.Equal(Quality.DoubleDouble, LastQuality(Conversions.Options(PcmAndDsd256(), defaults, cpuReference).Dsd.Qualities));
        BackendFlag[] flags =
        [
            new BackendFlag(fast, "-e"),
            new BackendFlag(vulkan, "-v"),
            new BackendFlag(reference, "-v"),
            new BackendFlag(new ChainBackend.Cpu(false), "-v"),
            new BackendFlag(cpuReference, "-v"),
        ];
        foreach (BackendFlag flag in flags)
        {
            RuntimeChain automatic = RuntimeChain.Resolve(null, defaults, new Source.Pcm(44_100, 16), Family48(), flag.Backend);
            Assert.Contains(automatic.Before, effect => effect.Effect.Count > 1 && effect.Effect[0] == "rate" && effect.Effect[1] == flag.Flag);
        }
        Assert.Equal(new Resampler(Quality.VeryHigh, Phase.Linear), ((Section.Pcm)Conversions.Options(PcmAndDsd256(), defaults, vulkan).Pcm.Defaults.Pcm!).Resampler);
        PlayerConversion veryHighResampler = PerSource(DsdSection(@"{""kind"": ""dac_maximum""}"), DsdSection(@"{""kind"": ""dac_maximum""}"));
        Assert.Empty(Conversions.Validate(veryHighResampler, PcmAndDsd256(), vulkan));
        List<Issue> refused = Conversions.Validate(veryHighResampler, PcmAndDsd256(), fast);
        Assert.NotEmpty(refused);
        Assert.All(refused, issue => Assert.Equal(new CodeAtField(IssueCode.ChoiceNotAllowed, Field.Resampler), CodeAtField.Of(issue)));
        // Quick resamples PCM sources at linear phase only
        JsonNode quick = JsonNode.Parse(DsdSection(@"{""kind"": ""dac_maximum""}"))!;
        quick["resampler"]!["quality"] = "quick";
        PlayerConversion quickPcm = PerSource(quick.ToJsonString(), DsdSection(@"{""kind"": ""dac_maximum""}"));
        Assert.Empty(Conversions.Validate(quickPcm, PcmAndDsd256(), vulkan));
        Assert.Equal(
            "rate -q 11289600",
            string.Join(' ', RuntimeChain.Resolve(null, quickPcm, new Source.Pcm(44_100, 16), PcmAndDsd256(), vulkan).Before[0].Effect));
        PlayerConversion quickDsd = PerSource(DsdSection(@"{""kind"": ""dac_maximum""}"), quick.ToJsonString());
        Assert.Equal(
            [new CodeAtField(IssueCode.ChoiceNotAllowed, Field.Resampler)],
            Conversions.Validate(quickDsd, PcmAndDsd256(), vulkan).Select(CodeAtField.Of));
        quick["resampler"]!["phase"] = "minimum";
        Assert.Equal(
            [new CodeAtField(IssueCode.ChoiceNotAllowed, Field.Resampler)],
            Conversions.Validate(PerSource(quick.ToJsonString(), DsdSection(@"{""kind"": ""dac_maximum""}")), PcmAndDsd256(), vulkan)
                .Select(CodeAtField.Of));
    }

    /// <summary>
    /// Dither runs only where needed, and the Shibata shapers only at the rates within 5% of their design rates
    /// </summary>
    [Fact]
    public void DitherRunsWhenNeededAndWithTheShibataShapers()
    {
        PlayerConversion shaped = PerSource(
            PcmSection(@"{""kind"": ""fixed"", ""hz"": 48000}", null, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""noise_shaping"", ""filter"": ""shibata-B3"", ""when_needed"": true}"),
            PcmSection(@"{""kind"": ""family_maximum""}", null, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""tpdf""}"));
        Assert.Empty(Conversions.Validate(shaped, Pcm9624(), new ChainBackend.Cpu(false)));
        RuntimeChain chain = RuntimeChain.Resolve(null, shaped, new Source.Pcm(96_000, 24), Pcm9624(), new ChainBackend.Cpu(false));
        Assert.Equal("dither -f shibata-B3 -a -p 16", string.Join(' ', chain.After[0].Effect));
        // The B shapers are designed for 44.1 and 48 kHz only, and the issue names those rates
        Issue unavailable = Assert.Single(Conversions.Validate(
            PerSource(
                PcmSection(@"{""kind"": ""fixed"", ""hz"": 96000}", null, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""noise_shaping"", ""filter"": ""shibata-B3""}"),
                PcmSection(@"{""kind"": ""family_maximum""}", null, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""tpdf""}")),
            Pcm9624(),
            new ChainBackend.Cpu(false)));
        Assert.Equal(IssueCode.NoiseShapingUnavailable, unavailable.Code);
        Assert.Equal([44_100u, 48_000u], unavailable.FilterRatesHz);
        Assert.Equal([44_100u, 48_000u, 88_200u, 96_000u, 192_000u], ShapingFilter.ShibataA0.RatesOf());
        Assert.Equal([8_000u, 11_025u, 16_000u, 22_050u, 32_000u, 44_100u, 48_000u], ShapingFilter.Shibata.RatesOf());
        Assert.Equal([44_100u, 48_000u], ShapingFilter.FWeighted.RatesOf());
        PlayerConversion none = PerSource(
            PcmSection(@"{""kind"": ""fixed"", ""hz"": 48000}", null, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""none"", ""when_needed"": true}"),
            PcmSection(@"{""kind"": ""family_maximum""}", null, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""tpdf""}"));
        Assert.Equal(
            [new CodeAtField(IssueCode.ChoiceNotAllowed, Field.Dither)],
            Conversions.Validate(none, Pcm9624(), new ChainBackend.Cpu(false)).Select(CodeAtField.Of));
    }

    /// <summary>
    /// A DSD section is refused for a trellis out of range, for options on the device modulator and for a source rate
    /// below every rate the player takes
    /// </summary>
    [Fact]
    public void DsdSectionRefusesTheModulatorAndRateItCannotRun()
    {
        JsonNode trellis = JsonNode.Parse(DsdSection(@"{""kind"": ""dac_maximum""}"))!;
        trellis["modulator"]!["trellis"] = JsonNode.Parse(@"{""order"": 2, ""paths"": 8, ""latency"": 1024}");
        PlayerConversion outOfRange = PerSource(trellis.ToJsonString(), trellis.ToJsonString());
        Assert.Equal(
            [new CodeAtField(IssueCode.TrellisOutOfRange, Field.Modulator), new CodeAtField(IssueCode.TrellisOutOfRange, Field.Modulator)],
            Conversions.Validate(outOfRange, PcmAndDsd256(), new ChainBackend.Cpu(false)).Select(CodeAtField.Of));
        JsonNode filtered = JsonNode.Parse(FixedDsdSection(5_644_800, ModulatorKind.SdmVulkan))!;
        filtered["modulator"]!["filter"] = "sdm-5";
        PlayerConversion deviceWithFilter = PerSource(filtered.ToJsonString(), filtered.ToJsonString());
        Assert.Equal(
            [new CodeAtField(IssueCode.ChoiceNotAllowed, Field.Modulator), new CodeAtField(IssueCode.ChoiceNotAllowed, Field.Modulator)],
            Conversions.Validate(deviceWithFilter, PcmAndDsd256(), new ChainBackend.Vulkan(VulkanProfile.Precise, true)).Select(CodeAtField.Of));
        PlayerConversion atSourceRate = PerSource(DsdSection(@"{""kind"": ""dac_maximum""}"), DsdSection(@"{""kind"": ""source""}"));
        List<Issue> issues = Conversions.Validate(atSourceRate, Capabilities([Pcm(44_100, 24, 32), Dsd(5_644_800)]), new ChainBackend.Cpu(false));
        this._output.WriteLine($"DSD128 only, at the source rate: {Json(issues)}");
        Assert.Equal([new CodeAtField(IssueCode.RateNotAccepted, Field.Rate)], issues.Select(CodeAtField.Of));
        Assert.Equal([2_822_400u], issues[0].SourceRatesHz);
    }

    /// <summary>
    /// Saving checks the conversion against every announced source
    /// </summary>
    [Fact]
    public void SavingChecksEveryAnnouncedSource()
    {
        ValidationCase[] cases =
        [
            new ValidationCase(
                "pcm_96_24 source rate, no ceiling",
                Pcm9624(),
                PerSource(
                    PcmSection(@"{""kind"": ""source""}", null, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""tpdf""}"),
                    PcmSection(@"{""kind"": ""family_maximum""}", null, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""tpdf""}")),
                [IssueCode.RateNotAccepted]),
            new ValidationCase(
                "pcm_96_24 source rate, ceiling 96 kHz",
                Pcm9624(),
                PerSource(
                    PcmSection(@"{""kind"": ""source""}", 96_000, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""tpdf""}"),
                    PcmSection(@"{""kind"": ""family_maximum""}", null, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""tpdf""}")),
                []),
            new ValidationCase(
                "pcm_96_24 DSD output",
                Pcm9624(),
                PerSource(
                    PcmSection(@"{""kind"": ""dac_maximum""}", null, @"{""kind"": ""fixed"", ""bits"": 32}", @"{""kind"": ""none""}"),
                    DsdSection(@"{""kind"": ""source""}")),
                [IssueCode.DepthNotAccepted, IssueCode.NoDsdOutput]),
            new ValidationCase(
                "pcm_96_24 shibata at the source rate",
                Pcm9624(),
                PerSource(
                    PcmSection(
                        @"{""kind"": ""source""}",
                        96_000,
                        @"{""kind"": ""fixed"", ""bits"": 16}",
                        @"{""kind"": ""noise_shaping"", ""filter"": ""shibata""}"),
                    PcmSection(
                        @"{""kind"": ""fixed"", ""hz"": 44100}",
                        null,
                        @"{""kind"": ""fixed"", ""bits"": 16}",
                        @"{""kind"": ""noise_shaping"", ""filter"": ""high-shibata""}")),
                [IssueCode.NoiseShapingUnavailable, IssueCode.NoiseShapingUnavailable]),
            new ValidationCase(
                "pcm_and_dsd256 dither at 32 bits",
                PcmAndDsd256(),
                PerSource(
                    PcmSection(@"{""kind"": ""source""}", 384_000, @"{""kind"": ""automatic""}", @"{""kind"": ""tpdf""}"),
                    DsdSection(@"{""kind"": ""fixed"", ""hz"": 22579200}")),
                [IssueCode.DitherNotApplicable, IssueCode.RateNotAccepted]),
            new ValidationCase(
                "pcm_and_dsd256 valid",
                PcmAndDsd256(),
                PerSource(
                    PcmSection(@"{""kind"": ""source""}", 384_000, @"{""kind"": ""automatic""}", @"{""kind"": ""none""}"),
                    DsdSection(@"{""kind"": ""dac_maximum""}")),
                []),
            new ValidationCase(
                "family_48 family maximum for DSD",
                Family48(),
                PerSource(
                    PcmSection(@"{""kind"": ""dac_maximum""}", 96_000, @"{""kind"": ""automatic""}", @"{""kind"": ""none""}"),
                    PcmSection(@"{""kind"": ""family_maximum""}", null, @"{""kind"": ""automatic""}", @"{""kind"": ""none""}")),
                [IssueCode.RateNotAccepted]),
            new ValidationCase(
                "family_48 ceiling across families",
                Family48(),
                PerSource(
                    PcmSection(@"{""kind"": ""source""}", 192_000, @"{""kind"": ""automatic""}", @"{""kind"": ""none""}"),
                    PcmSection(@"{""kind"": ""fixed"", ""hz"": 96000}", null, @"{""kind"": ""fixed"", ""bits"": 24}", @"{""kind"": ""none""}")),
                [IssueCode.RateNotAccepted]),
        ];
        foreach (ValidationCase validation in cases)
        {
            List<Issue> issues = Conversions.Validate(validation.Conversion, validation.Caps, new ChainBackend.Cpu(false));
            this._output.WriteLine($"{validation.Name}: {Json(issues)}");
            Assert.True(validation.Expected.SequenceEqual(Codes(issues)), validation.Name);
        }
        // The second family_48 case lists the 44.1 kHz family sources it cannot play
        List<Issue> crossing = Conversions.Validate(
            PerSource(
                PcmSection(@"{""kind"": ""source""}", 192_000, @"{""kind"": ""automatic""}", @"{""kind"": ""none""}"),
                PcmSection(@"{""kind"": ""fixed"", ""hz"": 96000}", null, @"{""kind"": ""fixed"", ""bits"": 24}", @"{""kind"": ""none""}")),
            Family48(),
            new ChainBackend.Cpu(false));
        Assert.Equal([44_100u, 88_200, 176_400, 352_800, 705_600], crossing[0].SourceRatesHz);
    }

    /// <summary>
    /// A saved conversion is refused once the player reconnects with fewer capabilities
    /// </summary>
    [Fact]
    public void ChangedCapabilitiesInvalidateTheSavedConversion()
    {
        PlayerConversion saved = PerSource(
            PcmSection(@"{""kind"": ""source""}", 384_000, @"{""kind"": ""automatic""}", @"{""kind"": ""none""}"),
            DsdSection(@"{""kind"": ""fixed"", ""hz"": 11289600}"));
        Assert.Empty(Conversions.Validate(saved, PcmAndDsd256(), new ChainBackend.Cpu(false)));
        List<Issue> issues = Conversions.Validate(saved, Pcm9624(), new ChainBackend.Cpu(false));
        this._output.WriteLine($"reconnected as pcm_96_24: {Json(issues)}");
        Assert.Equal([IssueCode.RateNotAccepted, IssueCode.NoDsdOutput], Codes(issues));
        ConversionRefusal refused = Assert.Throws<ConversionRefusal>(() =>
            RuntimeChain.Resolve(null, saved, new Source.Dsd(2_822_400), Pcm9624(), new ChainBackend.Cpu(false)));
        Assert.Equal([IssueCode.RateNotAccepted, IssueCode.NoDsdOutput], Codes(ConversionRefusal.IssuesOf(refused)));
    }

    /// <summary>
    /// Bit-perfect refuses a source the player does not take and leaves the others untouched
    /// </summary>
    [Fact]
    public void BitPerfectRefusesASourceThePlayerDoesNotTake()
    {
        PlayerConversion bitPerfect = Conversion(@"{""bit_perfect"": true, ""mode"": {""kind"": ""automatic""}}");
        foreach (Source source in new Source[] { new Source.Pcm(192_000, 24), new Source.Pcm(96_000, 32), new Source.Dsd(2_822_400) })
        {
            ConversionRefusal error = Assert.Throws<ConversionRefusal>(() =>
                RuntimeChain.Resolve(null, bitPerfect, source, Pcm9624(), new ChainBackend.Cpu(false)));
            List<Issue> issues = ConversionRefusal.IssuesOf(error);
            this._output.WriteLine($"bit-perfect {source}: {Json(issues)}");
            Assert.Equal([IssueCode.SourceNotAccepted], Codes(issues));
        }
        RuntimeChain chain = RuntimeChain.Resolve(null, bitPerfect, new Source.Pcm(96_000, 16), Pcm9624(), new ChainBackend.Cpu(false));
        Assert.Empty(chain.EffectArgs());
        Assert.Equal(Pcm(96_000, 24, 32), chain.Output);
    }

    /// <summary>
    /// A FIR profile needs a variant at every working rate the conversion reaches
    /// </summary>
    [Fact]
    public void FirVariantsCoverEveryWorkingRate()
    {
        PlayerConversion sourceRate = PerSource(
            PcmSection(@"{""kind"": ""source""}", 96_000, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""tpdf""}"),
            PcmSection(@"{""kind"": ""fixed"", ""hz"": 88200}", null, @"{""kind"": ""fixed"", ""bits"": 16}", @"{""kind"": ""tpdf""}"));
        SortedSet<uint> rates = Conversions.WorkingRates(sourceRate, Pcm9624(), new ChainBackend.Cpu(false));
        this._output.WriteLine($"working rates: [{string.Join(", ", rates)}]");
        Assert.Equal([44_100u, 48_000, 88_200, 96_000], rates);
        LoadedProfile profile = FirProfile([44_100, 48_000, 88_200]);
        List<Issue> issues = profile.MissingVariants(Conversions.WorkingRates(sourceRate, Pcm9624(), new ChainBackend.Cpu(false)));
        this._output.WriteLine($"missing: {Json(issues)}");
        Assert.Equal([Issue.MissingVariant("Sala", 96_000)], issues);
        PlayerConversion dsdOutput = PerSource(
            PcmSection(@"{""kind"": ""fixed"", ""hz"": 352800}", null, @"{""kind"": ""automatic""}", @"{""kind"": ""none""}"),
            DsdSection(@"{""kind"": ""source""}"));
        Assert.Equal([352_800u], Conversions.WorkingRates(dsdOutput, PcmAndDsd256(), new ChainBackend.Cpu(false)));
        ConversionRefusal error = Assert.Throws<ConversionRefusal>(() =>
            RuntimeChain.Resolve(profile, sourceRate, new Source.Pcm(96_000, null), Pcm9624(), new ChainBackend.Cpu(false)));
        Assert.Equal([IssueCode.FirVariantMissing], Codes(ConversionRefusal.IssuesOf(error)));
    }

    /// <summary>
    /// The automatic mode picks the expected output on each of its branches
    /// </summary>
    [Fact]
    public void AutomaticModeByBranch()
    {
        PlayerConversion automatic = PlayerConversion.Default;
        LoadedProfile profile = FirProfile(Conversions.PcmSourceRatesHz);
        AutomaticCase[] cases =
        [
            new AutomaticCase("PCM accepted, nothing to do", PcmAndDsd256(), new Source.Pcm(96_000, 24), false, ""),
            new AutomaticCase("PCM accepted, 16-bit player", Capabilities([Pcm(44_100, 16, 16), Pcm(48_000, 16, 16)]), new Source.Pcm(48_000, null), false, "dither -p 16"),
            new AutomaticCase("PCM accepted, with profile", Pcm9624(), new Source.Pcm(48_000, 24), true, "@48000#2"),
            new AutomaticCase("PCM not accepted, same family", Pcm9624(), new Source.Pcm(192_000, 24), false, "rate -v 96000"),
            new AutomaticCase("PCM not accepted, other family", Family48(), new Source.Pcm(88_200, 24), false, "rate -v 192000"),
            new AutomaticCase("DSD native", PcmAndDsd256(), new Source.Dsd(5_644_800), false, ""),
            new AutomaticCase("DSD with profile", PcmAndDsd256(), new Source.Dsd(5_644_800), true, "rate -v 5644800 sdm"),
            new AutomaticCase("DSD rate not accepted", PcmAndDsd256(), new Source.Dsd(22_579_200), false, "rate -v 11289600 sdm"),
            new AutomaticCase("DSD without DSD player", Pcm9624(), new Source.Dsd(2_822_400), false, "rate -v 352800 rate -v 88200"),
            new AutomaticCase("DSD, no 44.1 kHz family", Family48(), new Source.Dsd(2_822_400), false, "rate -v 352800 rate -v 192000"),
        ];
        foreach (AutomaticCase automaticCase in cases)
        {
            RuntimeChain chain = RuntimeChain.Resolve(
                automaticCase.WithProfile ? profile : null,
                automatic,
                automaticCase.Source,
                automaticCase.Caps,
                new ChainBackend.Cpu(false));
            string args = Args(chain);
            this._output.WriteLine($"{automaticCase.Name}: {args} -> {RuntimeChain.FormatJson(chain.Output)}");
            Assert.True(args.EndsWith(automaticCase.Tail, StringComparison.Ordinal), $"{automaticCase.Name}: {args}");
        }
        // A player without PCM gets PCM sources modulated to its highest DSD rate
        RuntimeChain dsdOnly = RuntimeChain.Resolve(
            null,
            automatic,
            new Source.Pcm(44_100, 16),
            Capabilities([Dsd(2_822_400), Dsd(5_644_800)]),
            new ChainBackend.Cpu(false));
        this._output.WriteLine($"PCM on a DSD-only player: {Args(dsdOnly)} -> {RuntimeChain.FormatJson(dsdOnly.Output)}");
        Assert.Equal("rate -v 5644800 sdm", Args(dsdOnly));
        // A profile whose elements are all bypassed leaves native DSD untouched
        LoadedProfile silent = profile with
        {
            Document = profile.Document with
            {
                HeadroomDb = 0.0,
                Elements = [profile.Document.Elements[0] with { Bypass = true }],
            },
        };
        RuntimeChain native = RuntimeChain.Resolve(silent, automatic, new Source.Dsd(5_644_800), PcmAndDsd256(), new ChainBackend.Cpu(false));
        this._output.WriteLine($"DSD native, profile without effects: {Args(native)} -> {RuntimeChain.FormatJson(native.Output)}");
        Assert.True(native.NativeDsd && native.EffectArgs().Count == 0);
        // A PCM-to-DSD output is reached from the per-source settings
        PlayerConversion toDsd = PerSource(DsdSection(@"{""kind"": ""dac_maximum""}"), DsdSection(@"{""kind"": ""dac_maximum""}"));
        RuntimeChain modulated = RuntimeChain.Resolve(null, toDsd, new Source.Pcm(44_100, 16), PcmAndDsd256(), new ChainBackend.Cpu(false));
        this._output.WriteLine($"PCM to DSD: {Args(modulated)}");
        Assert.Equal("rate -v 11289600 sdm", Args(modulated));
    }

    /// <summary>
    /// A PCM source modulated without a profile is resampled once, straight to the DSD rate
    /// </summary>
    [Fact]
    public void PcmModulatedWithoutProfileIsResampledOnce()
    {
        ChainBackend.Vulkan vulkan = new ChainBackend.Vulkan(VulkanProfile.Precise, true);
        ModulatorCase[] modulators =
        [
            new ModulatorCase(ModulatorKind.Sdm, new ChainBackend.Cpu(false), "sdm"),
            new ModulatorCase(ModulatorKind.Sdm, vulkan, "sdm"),
            new ModulatorCase(ModulatorKind.SdmVulkan, vulkan, "sdm-vulkan"),
        ];
        foreach (ModulatorCase modulator in modulators)
        {
            foreach (uint dsdRate in s_dsdRates)
            {
                PlayerConversion conversion = PerSource(FixedDsdSection(dsdRate, modulator.Kind), FixedDsdSection(dsdRate, modulator.Kind));
                foreach (uint sourceRate in Conversions.PcmSourceRatesHz)
                {
                    RuntimeChain chain = RuntimeChain.Resolve(null, conversion, new Source.Pcm(sourceRate, 24), AllDsd(), modulator.Backend);
                    string expected = $"rate -v {dsdRate} {modulator.Effect}";
                    Assert.Equal(expected, Args(chain));
                    Assert.Equal(Dsd(dsdRate), chain.Output);
                    List<SignalStep> steps = SignalPaths.ChainSteps(chain, new Front.Pcm(sourceRate));
                    Assert.Equal([StepKind.Resample, StepKind.Modulate, StepKind.Write], steps.Select(step => step.Kind));
                    Assert.Equal(StepFormat.Float(dsdRate), steps[0].Output);
                    Assert.Equal(new StepFormat.Dsd(dsdRate, 2), steps[1].Output);
                }
                this._output.WriteLine($"PCM to {dsdRate} with {modulator.Effect}: rate -v {dsdRate} {modulator.Effect}");
            }
        }

        // An attached profile without effects keeps the working rate, where its automatic headroom runs
        LoadedProfile profile = FirProfile([Conversions.DsdWorkingRateHz]);
        LoadedProfile silent = profile with
        {
            Document = profile.Document with
            {
                HeadroomDb = 0.0,
                Elements = [profile.Document.Elements[0] with { Bypass = true }],
            },
        };
        PlayerConversion toDsd128 = PerSource(FixedDsdSection(5_644_800, ModulatorKind.Sdm), FixedDsdSection(5_644_800, ModulatorKind.Sdm));
        foreach (bool autoHeadroom in new[] { false, true })
        {
            LoadedProfile effectless = silent with { Document = silent.Document with { AutoHeadroom = autoHeadroom } };
            RuntimeChain chain = RuntimeChain.Resolve(effectless, toDsd128, new Source.Pcm(96_000, 24), AllDsd(), new ChainBackend.Cpu(false));
            Assert.NotNull(chain.Dsp);
            Assert.Equal("rate -v 352800 rate -v 5644800 sdm", Args(chain));
        }
    }

    /// <summary>
    /// A modulation with a profile, or from a DSD source, passes through the DSD working rate
    /// </summary>
    [Fact]
    public void ModulationWithProfileOrFromDsdPassesThroughTheWorkingRate()
    {
        LoadedProfile profile = FirProfile([Conversions.DsdWorkingRateHz]);
        foreach (uint dsdRate in s_dsdRates)
        {
            PlayerConversion conversion = PerSource(FixedDsdSection(dsdRate, ModulatorKind.Sdm), FixedDsdSection(dsdRate, ModulatorKind.Sdm));
            foreach (uint sourceRate in Conversions.PcmSourceRatesHz)
            {
                RuntimeChain chain = RuntimeChain.Resolve(profile, conversion, new Source.Pcm(sourceRate, 24), AllDsd(), new ChainBackend.Cpu(false));
                string before = sourceRate == Conversions.DsdWorkingRateHz ? "" : "rate -v 352800";
                Assert.Equal(before, string.Join(' ', chain.Before.SelectMany(effect => effect.Effect)));
                Assert.NotNull(chain.Dsp);
                Assert.Equal($"rate -v {dsdRate} sdm", string.Join(' ', chain.After.SelectMany(effect => effect.Effect)));
                List<SignalStep> steps = SignalPaths.ChainSteps(chain, new Front.Pcm(sourceRate));
                Assert.Equal(new StepFormat.Dsd(dsdRate, 2), steps[steps.Count - 2].Output);
            }

            foreach (uint sourceRate in s_dsdRates)
            {
                if (sourceRate == dsdRate)
                    continue;
                RuntimeChain chain = RuntimeChain.Resolve(null, conversion, new Source.Dsd(sourceRate), AllDsd(), new ChainBackend.Cpu(false));
                Assert.Equal($"rate -v 352800 rate -v {dsdRate} sdm", Args(chain));
            }
        }
    }

    /// <summary>
    /// Opus is offered, with every bit rate, only to a player that declares it, and a saved Opus conversion is refused
    /// once the player no longer does; the automatic mode ignores it
    /// </summary>
    [Fact]
    public void OpusFollowsTheDeclaredCapabilities()
    {
        Capabilities opusPlayer = WithOpus(Pcm9624());
        Assert.Null(Conversions.Options(Pcm9624(), PlayerConversion.Default, new ChainBackend.Cpu(false)).Opus);
        Assert.Equal([96u, 128, 160, 192, 256, 320], Conversions.Options(opusPlayer, PlayerConversion.Default, new ChainBackend.Cpu(false)).Opus);

        PlayerConversion saved = Conversion(@"{""bit_perfect"": false, ""mode"": {""kind"": ""opus"", ""bitrate_kbps"": 192}}");
        Assert.Equal(new Mode.Opus(192), saved.Mode);
        Assert.Empty(Conversions.Validate(saved, opusPlayer, new ChainBackend.Cpu(false)));
        List<Issue> refused = Conversions.Validate(saved, Pcm9624(), new ChainBackend.Cpu(false));
        this._output.WriteLine($"Opus on a player without Opus: {Json(refused)}");
        Assert.Equal([new CodeAtField(IssueCode.OpusNotAccepted, Field.Output)], refused.Select(CodeAtField.Of));
        List<Issue> unknown = Conversions.Validate(saved with { Mode = new Mode.Opus(100) }, opusPlayer, new ChainBackend.Cpu(false));
        Assert.Equal([new CodeAtField(IssueCode.ChoiceNotAllowed, Field.Bitrate)], unknown.Select(CodeAtField.Of));

        foreach (Source source in new Source[] { new Source.Pcm(44_100, 16), new Source.Pcm(192_000, 24), new Source.Dsd(2_822_400) })
        {
            RuntimeChain plain = RuntimeChain.Resolve(null, PlayerConversion.Default, source, Pcm9624(), new ChainBackend.Cpu(false));
            RuntimeChain declared = RuntimeChain.Resolve(null, PlayerConversion.Default, source, opusPlayer, new ChainBackend.Cpu(false));
            Assert.Equal(plain.Output, declared.Output);
            Assert.Equal(Args(plain), Args(declared));
        }
    }

    /// <summary>
    /// Every source reaches the Opus encoder at 48 kHz, DSD through PCM, with the default resampler and no dither; the
    /// bit rate is part of the identity of the chain and of the write of SoX
    /// </summary>
    [Fact]
    public void OpusEncodesEverySourceAt48Kilohertz()
    {
        Capabilities opusPlayer = WithOpus(Pcm9624());
        PlayerConversion opus = new PlayerConversion(false, new Mode.Opus(192));
        OpusCase[] cases =
        [
            new OpusCase(new Source.Pcm(48_000, 24), ""),
            new OpusCase(new Source.Pcm(44_100, 16), "rate -v 48000"),
            new OpusCase(new Source.Pcm(192_000, 24), "rate -v 48000"),
            new OpusCase(new Source.Dsd(2_822_400), "rate -v 352800 rate -v 48000"),
        ];
        foreach (OpusCase opusCase in cases)
        {
            RuntimeChain chain = RuntimeChain.Resolve(null, opus, opusCase.Source, opusPlayer, new ChainBackend.Cpu(false));
            this._output.WriteLine($"{opusCase.Source}: {Args(chain)} -> {RuntimeChain.FormatJson(chain.Output)}");
            Assert.Equal(new AudioFormat.Opus { SampleRateHz = 48_000, Channels = 2 }, chain.Output);
            Assert.Equal(192u, chain.OpusBitrateKbps);
            Assert.Equal(opusCase.Args, Args(chain));
        }
        Assert.Equal([48_000u], Conversions.WorkingRates(opus, opusPlayer, new ChainBackend.Cpu(false)));
        Assert.Empty(FirProfile([48_000]).MissingVariants(Conversions.WorkingRates(opus, opusPlayer, new ChainBackend.Cpu(false))));

        Source cd = new Source.Pcm(44_100, 16);
        RuntimeChain encoded = RuntimeChain.Resolve(null, opus, cd, opusPlayer, new ChainBackend.Cpu(false));
        RuntimeChain lower = RuntimeChain.Resolve(null, new PlayerConversion(false, new Mode.Opus(128)), cd, opusPlayer, new ChainBackend.Cpu(false));
        Assert.NotEqual(encoded.Identity, lower.Identity);

        List<SignalStep> steps = SignalPaths.ChainSteps(encoded, new Front.Pcm(44_100));
        this._output.WriteLine($"steps: {string.Join(' ', steps.Select(step => step.Kind))}; sox {string.Join(' ', steps[^1].Args)}");
        Assert.Equal([StepKind.Resample, StepKind.Encode, StepKind.Write], steps.Select(step => step.Kind));
        Assert.Equal(new StepFormat.Opus(48_000, 2, 192), steps[^1].Output);
        Assert.EndsWith("-t opus -C -192 -r 48000 -c 2 - rate -v 48000", string.Join(' ', steps[^1].Args), StringComparison.Ordinal);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// An integer PCM stereo format
    /// </summary>
    private static AudioFormat Pcm(uint rate, ushort validBits, ushort slotBits) => new AudioFormat.Pcm
    {
        SampleType = PcmSampleType.SignedInteger,
        ValidBits = validBits,
        SlotBits = slotBits,
        Endianness = Endianness.Little,
        SampleRateHz = rate,
        Channels = 2,
    };

    /// <summary>
    /// A raw interleaved DSD stereo format
    /// </summary>
    private static AudioFormat Dsd(uint rate) => new AudioFormat.Dsd
    {
        Packing = DsdPacking.Raw,
        Layout = DsdLayout.Interleaved,
        BitRateHz = rate,
        Channels = 2,
        BitOrder = DsdBitOrder.MsbFirst,
    };

    /// <summary>
    /// PCM 44.1 to 384 kHz at 32 bits and DSD64 to DSD512
    /// </summary>
    private static Capabilities AllDsd() =>
        Capabilities(new uint[] { 44_100, 48_000, 88_200, 96_000, 176_400, 192_000, 352_800, 384_000 }
            .Select(rate => Pcm(rate, 32, 32))
            .Concat(s_dsdRates.Select(Dsd)));

    /// <summary>
    /// <paramref name="capabilities"/> with Opus as well
    /// </summary>
    private static Capabilities WithOpus(Capabilities capabilities) =>
        Capabilities([.. capabilities.Formats, new AudioFormat.Opus { SampleRateHz = 48_000, Channels = 2 }]);

    /// <summary>
    /// Capabilities that declare <paramref name="formats"/>
    /// </summary>
    private static Capabilities Capabilities(IEnumerable<AudioFormat> formats) =>
        new Capabilities { Formats = ValueList.Create<AudioFormat>([.. formats]), MaxAudioPayload = 16_384 };

    /// <summary>
    /// PCM only, 44.1 to 96 kHz, 16 and 24 bits
    /// </summary>
    private static Capabilities Pcm9624() =>
        Capabilities(new uint[] { 44_100, 48_000, 88_200, 96_000 }.SelectMany(rate => new[] { Pcm(rate, 16, 16), Pcm(rate, 24, 32) }));

    /// <summary>
    /// PCM 44.1 to 384 kHz at 32 bits and DSD64 to DSD256
    /// </summary>
    private static Capabilities PcmAndDsd256() =>
        Capabilities(new uint[] { 44_100, 48_000, 88_200, 96_000, 176_400, 192_000, 352_800, 384_000 }
            .Select(rate => Pcm(rate, 32, 32))
            .Concat(new uint[] { 2_822_400, 5_644_800, 11_289_600 }.Select(Dsd)));

    /// <summary>
    /// The 48 kHz family only, 24 bits
    /// </summary>
    private static Capabilities Family48() =>
        Capabilities(new uint[] { 48_000, 96_000, 192_000 }.Select(rate => Pcm(rate, 24, 32)));

    /// <summary>
    /// The conversion in <paramref name="json"/>
    /// </summary>
    private static PlayerConversion Conversion(string json) =>
        JsonSerializer.Deserialize(json, EngineJsonContext.Relaxed.PlayerConversion)!;

    /// <summary>
    /// A per-source conversion from the JSON of its two sections
    /// </summary>
    private static PlayerConversion PerSource(string pcm, string dsd) =>
        Conversion($@"{{""bit_perfect"": false, ""mode"": {{""kind"": ""per_source"", ""pcm"": {pcm}, ""dsd"": {dsd} }}}}");

    /// <summary>
    /// The JSON of a PCM section with the very high linear resampler
    /// </summary>
    private static string PcmSection(string rate, uint? limit, string depth, string dither)
    {
        string limitText = limit?.ToString() ?? "null";
        return $@"{{""output"": ""pcm"", ""rate"": {rate}, ""rate_limit_hz"": {limitText}, ""depth"": {depth}, "
            + $@"""dither"": {dither}, ""resampler"": {{""quality"": ""very_high"", ""phase"": ""linear""}}}}";
    }

    /// <summary>
    /// The JSON of a DSD section with the default <c>sdm</c> and the very high linear resampler
    /// </summary>
    private static string DsdSection(string rate) =>
        $@"{{""output"": ""dsd"", ""rate"": {rate}, ""modulator"": {{""kind"": ""sdm"", ""filter"": ""default"", ""trellis"": null}}, "
        + @"""resampler"": {""quality"": ""very_high"", ""phase"": ""linear""}}";

    /// <summary>
    /// The JSON of a DSD section at <paramref name="rateHz"/> with the modulator <paramref name="kind"/>
    /// </summary>
    private static string FixedDsdSection(uint rateHz, ModulatorKind kind)
    {
        JsonNode section = JsonNode.Parse(DsdSection($@"{{""kind"": ""fixed"", ""hz"": {rateHz}}}"))!;
        section["modulator"]!["kind"] = kind == ModulatorKind.SdmVulkan ? "sdm_vulkan" : "sdm";
        return section.ToJsonString();
    }

    /// <summary>
    /// The highest of <paramref name="qualities"/>
    /// </summary>
    private static Quality LastQuality(IReadOnlyList<Quality> qualities) => qualities[qualities.Count - 1];

    /// <summary>
    /// The section in <paramref name="json"/>
    /// </summary>
    private static Section ParseSection(string json) => JsonSerializer.Deserialize(json, EngineJsonContext.Relaxed.Section)!;

    /// <summary>
    /// The codes of <paramref name="issues"/>
    /// </summary>
    private static List<IssueCode> Codes(IEnumerable<Issue> issues) => issues.Select(issue => issue.Code).ToList();

    /// <summary>
    /// <paramref name="issues"/> as JSON
    /// </summary>
    private static string Json(List<Issue> issues) => JsonSerializer.Serialize(issues, EngineJsonContext.Relaxed.ListIssue);

    /// <summary>
    /// The effect arguments of <paramref name="chain"/>, space separated
    /// </summary>
    private static string Args(RuntimeChain chain) => string.Join(' ', chain.EffectArgs());

    /// <summary>
    /// A profile with one FIR element whose impulse has a variant at each of <paramref name="rates"/>
    /// </summary>
    private static LoadedProfile FirProfile(IEnumerable<uint> rates)
    {
        const string id = "00000000-0000-4000-8000-000000000002";
        SortedDictionary<uint, ResolvedVariant> variants = new SortedDictionary<uint, ResolvedVariant>();
        foreach (uint rate in rates)
        {
            variants[rate] = new ResolvedVariant(new string('0', 64), 0, 8, ["left", "right"]);
        }
        ImpulseResolver resolver = new ImpulseResolver();
        resolver.Entries[id] = new ResolvedImpulse(
            id,
            "Sala",
            [new ChannelRole.Route(1, 1), new ChannelRole.Route(2, 2)],
            variants);
        ProfileDocument document = JsonSerializer.Deserialize(
            @"{""format"": ""luxhpa-dsp-profile"", ""version"": 1, ""name"": ""Sala"", ""auto_headroom"": false, ""headroom_db"": -3.0, "
            + $@"""elements"": [{{""id"": ""e1"", ""name"": ""FIR"", ""bypass"": false, ""type"": ""fir"", ""impulse_id"": ""{id}""}}]}}",
            EngineJsonContext.Relaxed.ProfileDocument)!.Validate(2);
        return new LoadedProfile(document, resolver);
    }

    #endregion

    #region Nested types

    /// <summary>
    /// Capabilities with the name the output prints
    /// </summary>
    /// <param name="Name">The name of the player</param>
    /// <param name="Caps">Its capabilities</param>
    private sealed record NamedCapabilities(string Name, Capabilities Caps);

    /// <summary>
    /// A DSD source and the output it reaches at the source rate
    /// </summary>
    /// <param name="SourceHz">The bit rate of the source</param>
    /// <param name="OutputHz">The bit rate of the output</param>
    private sealed record DsdRateCase(uint SourceHz, uint OutputHz);

    /// <summary>
    /// A backend and the <c>rate</c> quality flag of its automatic choice
    /// </summary>
    /// <param name="Backend">Where the chain runs</param>
    /// <param name="Flag">The expected <c>rate</c> flag</param>
    private sealed record BackendFlag(ChainBackend Backend, string Flag);

    /// <summary>
    /// The code of an issue and the field it concerns
    /// </summary>
    /// <param name="Code">What is wrong</param>
    /// <param name="Field">The settings field concerned</param>
    private sealed record CodeAtField(IssueCode Code, Field? Field)
    {
        /// <summary>
        /// The code and field of <paramref name="issue"/>
        /// </summary>
        public static CodeAtField Of(Issue issue) => new CodeAtField(issue.Code, issue.Field);
    }

    /// <summary>
    /// A conversion saved on a player and the issues expected from it
    /// </summary>
    /// <param name="Name">What the case checks</param>
    /// <param name="Caps">The capabilities of the player</param>
    /// <param name="Conversion">The saved conversion</param>
    /// <param name="Expected">The codes of the expected issues, in order</param>
    private sealed record ValidationCase(string Name, Capabilities Caps, PlayerConversion Conversion, IssueCode[] Expected);

    /// <summary>
    /// A source on a player in automatic mode and the end of its effect arguments
    /// </summary>
    /// <param name="Name">What the case checks</param>
    /// <param name="Caps">The capabilities of the player</param>
    /// <param name="Source">The source</param>
    /// <param name="WithProfile">Whether a FIR profile is attached</param>
    /// <param name="Tail">The expected end of the effect arguments</param>
    private sealed record AutomaticCase(string Name, Capabilities Caps, Source Source, bool WithProfile, string Tail);

    /// <summary>
    /// A source encoded to Opus and the effect arguments of its chain
    /// </summary>
    /// <param name="Source">The source</param>
    /// <param name="Args">The expected effect arguments</param>
    private sealed record OpusCase(Source Source, string Args);

    /// <summary>
    /// A modulator on a backend and the effect it produces
    /// </summary>
    /// <param name="Kind">The modulator</param>
    /// <param name="Backend">Where the chain runs</param>
    /// <param name="Effect">The expected modulator effect</param>
    private sealed record ModulatorCase(ModulatorKind Kind, ChainBackend Backend, string Effect);

    #endregion
}
