// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Profiles;
using LuxHPA.Common.Database;
using Microsoft.Extensions.Logging.Abstractions;
using System.Globalization;
using System.Numerics;
using System.Runtime.Versioning;
using System.Text;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The computed headroom of a compiled chain against the peak of its response, evaluated directly from the
/// coefficients. A script exports the coefficients of the filters in the place of SoX.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class AutoHeadroomTests : IAsyncLifetime
{
    #region Constants

    /// <summary>
    /// The rate of the chains
    /// </summary>
    private const uint Rate = 44_100;

    /// <summary>
    /// The coefficient export of the engine for a <c>biquad</c> and an <c>equalizer</c>
    /// </summary>
    private const string Program = """
        #!/bin/sh
        [ "$1" = --plot ] || exit 1
        rate=$4
        shift 8
        exec awk -v rate="$rate" -v effect="$*" 'BEGIN {
            split(effect, a, " ")
            if (a[1] == "biquad") {
                b0 = a[2]; b1 = a[3]; b2 = a[4]; a0 = a[5]; a1 = a[6]; a2 = a[7]
            } else {
                w = 2 * atan2(0, -1) * a[2] / rate; g = 10 ^ (a[4] / 40); s = sin(w) / (2 * (a[3] + 0))
                b0 = 1 + s * g; b1 = -2 * cos(w); b2 = 1 - s * g; a0 = 1 + s / g; a1 = b1; a2 = 1 - s / g
            }
            printf "# SoX effect: %s\n# IIR filter\n# rate: %s\n", a[1], rate
            printf "# name: b\n# type: matrix\n# rows: 3\n# columns: 1\n%.17g\n%.17g\n%.17g\n", b0 / a0, b1 / a0, b2 / a0
            printf "# name: a\n# type: matrix\n# rows: 3\n# columns: 1\n1\n%.17g\n%.17g\n", a1 / a0, a2 / a0
        }'
        """;

    #endregion

    #region Fields

    /// <summary>
    /// The database of the impulses, whose directory holds their files and the script
    /// </summary>
    private readonly TemporaryDatabase _temporary = new TemporaryDatabase();

    /// <summary>
    /// The impulses of the profiles
    /// </summary>
    private ImpulseLibrary _library = null!;

    /// <summary>
    /// The analyzer of the peak gain
    /// </summary>
    private ResponseAnalyzer _analyzer = null!;

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        string directory = Path.GetDirectoryName(this._temporary.File)!;
        string script = Path.Combine(directory, "engine");
        await File.WriteAllTextAsync(script, Program);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        SqliteDatabase database = await this._temporary.OpenAsync();
        SoxEngine engine = await SoxEngine.VerifyAsync(script, NullLogger.Instance, CancellationToken.None);
        this._library = new ImpulseLibrary(database, directory, engine, NullLogger.Instance);
        this._analyzer = new ResponseAnalyzer(new ProfileRepository(database, this._library), this._library, NullLogger.Instance);
    }

    /// <inheritdoc/>
    public Task DisposeAsync()
    {
        this._temporary.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>
    /// A long FIR whose peak lies between the points of a transform of its length, and of twice it
    /// </summary>
    [Fact]
    public async Task TheHeadroomCoversAPeakBetweenTheBins()
    {
        const int Taps = 65_536;
        const double Cycles = 1000.25 / Taps;
        double[] taps = Enumerable.Range(0, Taps).Select(tap => 4.0 / Taps * Math.Cos(Math.Tau * Cycles * tap)).ToArray();
        double peak = HighestGain([taps], Cycles - 1.0 / Taps, Cycles + 1.0 / Taps, 200);
        AssertCovers(peak, await this.HeadroomAsync(await this.FirAsync(taps)));
    }

    /// <summary>
    /// Two FIRs in series, whose response has twice the detail of each one
    /// </summary>
    [Fact]
    public async Task TheHeadroomCoversTwoFirsInSeries()
    {
        const int Taps = 60_000;
        const double Cycles = 9000.3 / Taps;
        const double Apart = 0.7 / Taps;
        double[] first = Enumerable.Range(0, Taps).Select(tap => 4.0 / Taps * Math.Cos(Math.Tau * Cycles * tap)).ToArray();
        double[] second = Enumerable.Range(0, Taps).Select(tap => 4.0 / Taps * Math.Cos(Math.Tau * (Cycles + Apart) * tap)).ToArray();
        double peak = HighestGain([first, second], Cycles - 1.0 / Taps, Cycles + 2.0 / Taps, 300);
        AssertCovers(peak, await this.HeadroomAsync(await this.FirAsync(first), await this.FirAsync(second)));
    }

    /// <summary>
    /// A biquad whose peak is narrower than the distance between the points of the grid
    /// </summary>
    /// <param name="hz">The frequency of the pole</param>
    /// <param name="radius">The distance of the pole from the origin</param>
    [Theory]
    [InlineData(700.0, 0.9999999)]
    [InlineData(0.05, 0.999999)]
    [InlineData(22_049.99, 0.999999)]
    public async Task TheHeadroomCoversANarrowBiquad(double hz, double radius)
    {
        double angle = Math.Tau * hz / Rate;
        double a1 = -2.0 * radius * Math.Cos(angle);
        double a2 = radius * radius;
        BiquadElement biquad = new BiquadElement("b", "", false, Channels.All, 1e-4, 0.0, 0.0, 1.0, a1, a2);
        double peak = 0.0;
        for (int step = -2000; step <= 2000; step++)
        {
            Complex z = Complex.FromPolarCoordinates(1.0, -angle - step * (1.0 - radius) / 500.0);
            peak = Math.Max(peak, 1e-4 / (1.0 + a1 * z + a2 * z * z).Magnitude);
        }

        AssertCovers(20.0 * Math.Log10(peak), await this.HeadroomAsync(biquad));
    }

    /// <summary>
    /// The paths of a delayed and a direct channel that two crossfeeds mix again
    /// </summary>
    [Fact]
    public async Task TheHeadroomCoversTheEchoesOfTwoMixes()
    {
        Channels left = new Channels([1]);
        double[] route = [1.0];
        double[] inverted = [-1.0];
        FirElement bank = await this.FirAsync(route, route, inverted, route);
        double headroom = await this.HeadroomAsync(bank, new DelayElement("d", "", false, left, 40.0), bank with { Id = "again" });

        // Each output is the sum of four paths of gain 1 whose echoes align
        AssertCovers(20.0 * Math.Log10(2.0 * Math.Sqrt(2.0)), headroom);
    }

    /// <summary>
    /// Equalizer bands: a peak alone, two that add up and bands that only attenuate
    /// </summary>
    /// <param name="bands">The frequency, the quality factor and the gain of each band</param>
    /// <param name="expected">The headroom</param>
    [Theory]
    [InlineData(new[] { 1000.0, 1.0, 3.005 }, -3.01)]
    [InlineData(new[] { 31.0, 100.0, 6.005 }, -6.01)]
    [InlineData(new[] { 100.0, 0.7, 4.0, 160.0, 1.4, 5.0 }, -7.82)]
    [InlineData(new[] { 2000.0, 1.0, -4.005 }, 0.0)]
    public async Task TheHeadroomOfEqualizersIsTheirPeak(double[] bands, double expected)
    {
        Element[] elements = bands.Chunk(3)
            .Select((band, index) => (Element)new EqElement($"eq{index}", "", false, Channels.All, EqShape.Peak, band[0], band[1], band[2]))
            .ToArray();
        Assert.Equal(expected, await this.HeadroomAsync(elements), 9);
    }

    /// <summary>
    /// The gain goes after the silence that lets the tail of the FIR out, and takes the margin of the caller
    /// </summary>
    [Fact]
    public async Task TheHeadroomFollowsThePaddingAndTakesTheMargin()
    {
        using PreparedChain prepared = await this.PrepareAsync([await this.FirAsync([0.0, 1.5, 0.0]), new GainElement("g", "", false, Channels.All, 2.0)], 3.04);
        double expected = -Math.Ceiling((20.0 * Math.Log10(1.5) + 2.0 + 3.04) * 100.0) / 100.0;
        Assert.Equal(expected, prepared.HeadroomDb, 9);
        Assert.IsType<StageRole.Pad>(prepared.Chain.Stages[0].Role);
        Assert.Equal(new StageRole.Headroom(expected, true), prepared.Chain.Stages[1].Role);
        Assert.Equal(["gain", Compiler.Number(expected)], prepared.Chain.Stages[1].Effects[0]);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The headroom covers the peak and goes no further than the next hundredth of a dB, with the rounding of the
    /// computation
    /// </summary>
    /// <param name="peakDb">The peak of the chain</param>
    /// <param name="headroomDb">The computed headroom</param>
    private static void AssertCovers(double peakDb, double headroomDb) => Assert.InRange(-headroomDb, peakDb - 1e-6, peakDb + 0.010001);

    /// <summary>
    /// The highest gain of FIRs in series between two frequencies, from their coefficients
    /// </summary>
    /// <param name="filters">The coefficients of each FIR</param>
    /// <param name="from">The first frequency, in cycles per sample</param>
    /// <param name="to">The last frequency, in cycles per sample</param>
    /// <param name="steps">The frequencies evaluated</param>
    /// <returns>The gain, in dB</returns>
    private static double HighestGain(double[][] filters, double from, double to, int steps) =>
        20.0 * Math.Log10(Enumerable.Range(0, steps + 1).AsParallel().Max(step =>
        {
            double cycles = from + (to - from) * step / steps;
            return filters.Aggregate(1.0, (gain, taps) => gain * taps
                .Select((tap, index) => Complex.FromPolarCoordinates(tap, -Math.Tau * cycles * index))
                .Aggregate(Complex.Zero, (sum, value) => sum + value).Magnitude);
        }));

    /// <summary>
    /// Adds an impulse to the library, with a file channel for each argument
    /// </summary>
    /// <param name="channels">The coefficients of each file channel</param>
    /// <returns>The element that filters with it</returns>
    private async Task<FirElement> FirAsync(params double[][] channels)
    {
        StringBuilder text = new StringBuilder();
        for (int tap = 0; tap < channels[0].Length; tap++)
            text.AppendJoin(' ', channels.Select(channel => channel[tap].ToString("R", CultureInfo.InvariantCulture))).Append('\n');
        string name = Guid.NewGuid().ToString();
        FirImpulse impulse = await this._library.CreateAsync(
            name,
            new Upload("impulse.txt", UploadFormat.Text, Rate),
            Encoding.ASCII.GetBytes(text.ToString()),
            CancellationToken.None);
        return new FirElement(name, "", false, impulse.Id);
    }

    /// <summary>
    /// The computed headroom of a profile
    /// </summary>
    /// <param name="elements">The elements of the profile</param>
    /// <returns>The headroom, in dB</returns>
    private async Task<double> HeadroomAsync(params Element[] elements)
    {
        using PreparedChain prepared = await this.PrepareAsync(elements, 0.0);
        return prepared.HeadroomDb;
    }

    /// <summary>
    /// Compiles a profile, binds its impulses and adds its headroom, as the preparation of a track does
    /// </summary>
    /// <param name="elements">The elements of the profile</param>
    /// <param name="marginDb">The margin added to the peak gain</param>
    /// <returns>The chain with its headroom</returns>
    private async Task<PreparedChain> PrepareAsync(Element[] elements, double marginDb)
    {
        ProfileDocument document = new ProfileDocument(ProfileDocument.FormatName, ProfileDocument.SchemaVersion, "profile", true, 0.0, elements);
        ImpulseResolver resolver = await this._library.ResolverForIdsAsync(Compiler.ImpulseIds(document));
        CompiledChain chain = Compiler.Compile(document, Rate, 2, resolver);
        List<string> digests = Preparation.BindImpulseFiles(this._library.Storage, chain);
        double headroom = await Preparation.AddAutoHeadroomAsync(this._analyzer, chain, digests, "engine", marginDb, CancellationToken.None);
        return new PreparedChain(resolver, chain, headroom);
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A compiled chain with its headroom, which holds its impulses until it is disposed
    /// </summary>
    /// <param name="Resolver">The impulses of the chain</param>
    /// <param name="Chain">The chain</param>
    /// <param name="HeadroomDb">The headroom, in dB</param>
    private sealed record PreparedChain(ImpulseResolver Resolver, CompiledChain Chain, double HeadroomDb) : IDisposable
    {
        #region Public methods

        /// <inheritdoc/>
        public void Dispose() => this.Resolver.Dispose();

        #endregion
    }

    #endregion
}
