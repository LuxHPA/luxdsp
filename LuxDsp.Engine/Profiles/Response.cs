// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Extensions.Logging;
using MathNet.Numerics.IntegralTransforms;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Pipeline;
using LuxHPA.Common;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Engine.Profiles;

/// <summary>
/// What an analysis covers: the whole chain or one element
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Chain), "chain")]
[JsonDerivedType(typeof(Element), "element")]
public abstract record Scope
{
    /// <summary>
    /// The whole chain
    /// </summary>
    public sealed record Chain : Scope;

    /// <summary>
    /// One element of the document
    /// </summary>
    /// <param name="ElementId">The id of the element</param>
    public sealed record Element(string ElementId) : Scope;
}

/// <summary>
/// Logarithmic frequency grid requested for an analysis
/// </summary>
/// <param name="MinimumHz">The first frequency</param>
/// <param name="MaximumHz">The last frequency</param>
/// <param name="Points">The frequencies, from 2 to 1024</param>
public sealed record Grid(double MinimumHz, double MaximumHz, ulong Points)
{
    #region Public methods

    /// <summary>
    /// The default grid: 20 Hz to 20 kHz or Nyquist, 512 points
    /// </summary>
    /// <param name="rate">The rate of the chain</param>
    /// <returns>The grid</returns>
    public static Grid ForPcmRate(uint rate) => new Grid(20.0, Math.Min(rate / 2.0, 20_000.0), 512);

    /// <summary>
    /// Whether the bounds and the point count are valid: 0 &lt; minimum_hz &lt; maximum_hz and 2 to 1024 points
    /// </summary>
    /// <returns>Whether the grid is valid</returns>
    public bool Valid() =>
        double.IsFinite(this.MinimumHz) && double.IsFinite(this.MaximumHz) && this.MinimumHz > 0.0 && this.MaximumHz > this.MinimumHz && this.Points >= 2 && this.Points <= 1024;

    #endregion
}

/// <summary>
/// Response from one input channel to one output channel, at each analysed frequency
/// </summary>
/// <param name="InputChannel">The input, from 1</param>
/// <param name="OutputChannel">The output, from 1</param>
/// <param name="Real">The real part</param>
/// <param name="Imaginary">The imaginary part</param>
/// <param name="MagnitudeDb">The magnitude; <see langword="null"/> where it is zero</param>
/// <param name="PhaseRad">The phase</param>
public sealed record Transfer(
    ushort InputChannel,
    ushort OutputChannel,
    List<double> Real,
    List<double> Imaginary,
    List<double?> MagnitudeDb,
    List<double> PhaseRad);

/// <summary>
/// How an analysis was computed
/// </summary>
/// <param name="Kind">The source of the response</param>
/// <param name="SoxFingerprint">The engine that exported the filter coefficients</param>
/// <param name="FrequencySampling">How the frequencies were chosen</param>
public sealed record Method(string Kind, string SoxFingerprint, string FrequencySampling);

/// <summary>
/// The response of a chain or element on its frequency grid
/// </summary>
/// <param name="Scope">What the analysis covers</param>
/// <param name="ProcessingRateHz">The rate of the chain</param>
/// <param name="FrequencyHz">The analysed frequencies</param>
/// <param name="Transfers">Every input to every output</param>
/// <param name="AnalysisHash">Identity of the analysed chain</param>
/// <param name="Method">How it was computed</param>
public sealed record Analysis(
    Scope Scope,
    uint ProcessingRateHz,
    List<double> FrequencyHz,
    List<Transfer> Transfers,
    string AnalysisHash,
    Method Method);

/// <summary>
/// The response of a profile document at an analysis rate, with the headroom of its chain
/// </summary>
/// <param name="HeadroomDb">
/// The headroom of the chain at the analysis rate: the document's, or the computed one without rate conversion
/// </param>
/// <param name="Analysis">The response</param>
public sealed record DocumentAnalysis(double HeadroomDb, Analysis Analysis);

/// <summary>
/// The FFT bins an analysis samples, with their frequencies
/// </summary>
/// <param name="Bins">The bins, ascending and distinct</param>
/// <param name="Frequencies">The frequency of each bin</param>
internal sealed record GridSampling(List<int> Bins, List<double> Frequencies);

/// <summary>
/// A block of contiguous FFT bins, whose largest value stands for it
/// </summary>
/// <param name="First">The first bin</param>
/// <param name="Last">The last bin, included</param>
internal sealed record BinBlock(int First, int Last);

/// <summary>
/// Amplitude and phase of a compiled profile chain, or of one of its elements, from the coefficients the chain runs
/// with: FIR files are read, IIR filters are exported by SoX and the other effects are described directly. The
/// analyses and the peak gains are cached.
/// </summary>
public sealed class ResponseAnalyzer
{
    #region Constants

    /// <summary>
    /// Shortest transform of an analysis
    /// </summary>
    internal const int MinFft = 65_536;

    /// <summary>
    /// Bytes the analysis cache may charge in all
    /// </summary>
    private const int CacheLimit = 64 * 1024 * 1024;

    /// <summary>
    /// Density of the grid the peak gain is searched on: a peak with Q 100 is sampled within 0.1% of its centre
    /// </summary>
    private const double PeakPointsPerOctave = 1024.0;

    /// <summary>
    /// Most points the peak gain samples the FIR spectra on: beyond it each point takes the largest value of a block
    /// of contiguous bins
    /// </summary>
    private const int PeakFirPoints = 1 << 17;

    /// <summary>
    /// Peak gains kept; the cache starts over when it is full
    /// </summary>
    private const int PeakCacheEntries = 256;

    /// <summary>
    /// Largest coefficient export accepted
    /// </summary>
    private const int ExportLimit = 16 * 1024 * 1024;

    /// <summary>
    /// Header line that opens a SoX coefficient export and names the effect
    /// </summary>
    private const string EffectHeader = "# SoX effect:";

    /// <summary>
    /// Header line of a SoX coefficient export that gives the sample rate
    /// </summary>
    private const string RateHeader = "# rate: ";

    /// <summary>
    /// Header line of a coefficient matrix that gives its row count
    /// </summary>
    private const string RowsHeader = "# rows: ";

    /// <summary>
    /// Prefix of the channel selector argument of the SoX filter effects
    /// </summary>
    private const string ChannelsPrefix = "--channels=";

    #endregion

    #region Static fields

    /// <summary>
    /// Longest time the coefficient export may take before it is killed
    /// </summary>
    private static readonly TimeSpan s_exportTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Time a killed export has to be reaped, with its output
    /// </summary>
    private static readonly TimeSpan s_cleanupBudget = TimeSpan.FromSeconds(12);

    #endregion

    #region Fields

    /// <summary>
    /// The profile repository that validates the analysed documents
    /// </summary>
    private readonly ProfileRepository _repository;

    /// <summary>
    /// The impulses and the SoX engine of the analyses
    /// </summary>
    private readonly ImpulseLibrary _library;

    /// <summary>
    /// The log of the analyses
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// Analyses in least recently used order, with the bytes they are charged
    /// </summary>
    private readonly LinkedList<CacheEntry> _cache = new LinkedList<CacheEntry>();

    /// <summary>
    /// The bytes the cached analyses are charged
    /// </summary>
    private int _cacheBytes;

    /// <summary>
    /// The locks of the analyses in progress, by key, with the requests that hold or wait for them
    /// </summary>
    private readonly Dictionary<string, InflightAnalysis> _inflight = new Dictionary<string, InflightAnalysis>(StringComparer.Ordinal);

    /// <summary>
    /// The peak gains computed, by chain key
    /// </summary>
    private readonly Dictionary<string, double> _peaks = new Dictionary<string, double>(StringComparer.Ordinal);

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the analyzer of the documents of <paramref name="repository"/> over the impulses of <paramref name="library"/>
    /// </summary>
    /// <param name="repository">The profile repository that validates the analysed documents</param>
    /// <param name="library">The impulses and the SoX engine of the analyses</param>
    /// <param name="logger">The log of the analyses</param>
    public ResponseAnalyzer(ProfileRepository repository, ImpulseLibrary library, ILogger logger)
    {
        this._repository = repository;
        this._library = library;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The response of <paramref name="document"/> compiled at <paramref name="rate"/>, on <paramref name="grid"/>
    /// or the grid for the rate. Identical concurrent requests wait for the first one and read its cached result.
    /// </summary>
    /// <param name="document">The document</param>
    /// <param name="scope">What the analysis covers: the whole chain or one element</param>
    /// <param name="rate">The analysis rate</param>
    /// <param name="grid">The frequency grid; <see langword="null"/> for the grid for the rate</param>
    /// <param name="cancellation">Cancels the analysis</param>
    /// <returns>The response, with the headroom of the chain</returns>
    /// <exception cref="EngineError">The document is invalid, or the analysis failed</exception>
    public async Task<DocumentAnalysis> AnalyzeDocumentAsync(ProfileDocument document, Scope scope, uint rate, Grid? grid, CancellationToken cancellation)
    {
        try
        {
            await this._library.Engine.AnalysisJobs.WaitAsync(cancellation);
        }
        catch (OperationCanceledException)
        {
            throw EngineError.Unprocessable("response_analysis_failed");
        }

        try
        {
            LoadedProfile validated = await this._repository.ValidateAsync(document);
            using (validated.Resolver)
            {
                CompiledChain chain = Compiler.Compile(validated.Document, rate, PipelineFormat.OutputChannels, validated.Resolver);
                string fingerprint;
                List<string> digests;
                double headroomDb;
                try
                {
                    fingerprint = this._library.Engine.Fingerprint;
                    digests = Preparation.BindImpulseFiles(this._library.Storage, chain);

                    // The headroom follows the whole chain, before an element is singled out
                    headroomDb = chain.AutoHeadroom
                        ? await Preparation.AddAutoHeadroomAsync(this, chain, digests, fingerprint, 0.0, cancellation)
                        : validated.Document.HeadroomDb;
                }
                catch (InvalidOperationException)
                {
                    throw EngineError.Unprocessable("response_analysis_failed");
                }

                if (scope is Scope.Element scopeElement)
                {
                    chain.Stages.RemoveAll(stage => stage.ElementId != scopeElement.ElementId);
                    if (chain.Stages.Count == 0)
                        throw EngineError.NotFound("element");
                }

                List<string> effects = chain.Stages.SelectMany(stage => stage.Effects.Select(effect => string.Join(' ', effect))).ToList();
                string analysisHash = Support.Sha256Hex(
                    $"{{\"algorithm\":\"profile-response-v1\",\"channels\":{chain.Channels},\"effects\":{JsonStrings(effects)},\"impulses\":{JsonStrings(digests)},\"rate_hz\":{chain.RateHz},\"sox_fingerprint\":{JsonString(fingerprint)}}}");
                grid ??= Grid.ForPcmRate(chain.RateHz);
                string key = Support.Sha256Hex(
                    $"profile-response\n{analysisHash}\n{JsonSerializer.Serialize(scope, EngineJsonContext.Relaxed.Scope)}\n{JsonSerializer.Serialize(grid, EngineJsonContext.Relaxed.Grid)}");
                SemaphoreSlim coalesced = this.JoinInflight(key);
                try
                {
                    try
                    {
                        await coalesced.WaitAsync(cancellation);
                    }
                    catch (OperationCanceledException)
                    {
                        throw EngineError.Unprocessable("response_analysis_failed");
                    }

                    try
                    {
                        Analysis? cached = this.TakeCached(key);
                        if (cached is not null)
                            return new DocumentAnalysis(headroomDb, cached);

                        Analysis analysis;
                        try
                        {
                            analysis = await this.ComputeAnalysisAsync(chain, scope, grid, analysisHash, fingerprint, cancellation);
                        }
                        catch (InvalidOperationException)
                        {
                            throw EngineError.Unprocessable("response_analysis_failed");
                        }

                        this.StoreCached(key, analysis);
                        return new DocumentAnalysis(headroomDb, analysis);
                    }
                    finally
                    {
                        coalesced.Release();
                    }
                }
                finally
                {
                    this.LeaveInflight(key);
                }
            }
        }
        finally
        {
            this._library.Engine.AnalysisJobs.Release();
        }
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// FFT bins nearest to a logarithmic grid, deduplicated, with their frequencies
    /// </summary>
    /// <param name="grid">The grid</param>
    /// <param name="rate">The rate of the chain</param>
    /// <param name="fftLength">The FFT length</param>
    /// <returns>The bins, ascending and distinct, with their frequencies</returns>
    internal static GridSampling GridBins(Grid grid, uint rate, int fftLength)
    {
        SortedSet<int> bins = new SortedSet<int>();
        for (ulong index = 0; index < grid.Points; index++)
        {
            double fraction = (double)index / (grid.Points - 1);
            double frequency = grid.MinimumHz * Math.Pow(grid.MaximumHz / grid.MinimumHz, fraction);
            bins.Add((int)Math.Clamp(Math.Round(frequency * fftLength / rate, MidpointRounding.AwayFromZero), 0.0, fftLength / 2));
        }

        return new GridSampling(bins.ToList(), bins.Select(bin => (double)bin * rate / fftLength).ToList());
    }

    /// <summary>
    /// Response of FIR coefficients at each block of bins, the bin of largest magnitude standing for the block,
    /// referred to the nominal centre <c>len-1-(len&gt;&gt;1)</c> that the SoX <c>fir</c> effect compensates
    /// </summary>
    /// <param name="coefficients">The FIR coefficients</param>
    /// <param name="blocks">The blocks of bins</param>
    /// <param name="fftLength">The FFT length</param>
    /// <returns>The response at each block</returns>
    internal static List<Complex> FirSpectrum(double[] coefficients, IReadOnlyList<BinBlock> blocks, int fftLength)
    {
        int prePeak = coefficients.Length - 1 - (coefficients.Length >> 1);
        Complex[] spectrum = new Complex[fftLength];
        for (int index = 0; index < coefficients.Length; index++)
        {
            spectrum[index] = new Complex(coefficients[index], 0.0);
        }

        Fourier.Forward(spectrum, FourierOptions.NoScaling);
        List<Complex> result = new List<Complex>(blocks.Count);
        foreach (BinBlock block in blocks)
        {
            // On equal magnitudes the last bin of the block stands for it
            int bin = block.First;
            for (int candidate = block.First + 1; candidate <= block.Last; candidate++)
            {
                Complex candidateValue = spectrum[candidate];
                Complex binValue = spectrum[bin];
                if (candidateValue.Real * candidateValue.Real + candidateValue.Imaginary * candidateValue.Imaginary
                    >= binValue.Real * binValue.Real + binValue.Imaginary * binValue.Imaginary)
                {
                    bin = candidate;
                }
            }

            result.Add(spectrum[bin] * Complex.FromPolarCoordinates(1.0, Math.Tau * bin * prePeak / fftLength));
        }

        return result;
    }

    /// <summary>
    /// The JSON array of <paramref name="values"/>, escaped as <see cref="JsonString"/> escapes, so that a key does
    /// not depend on the JSON encoder
    /// </summary>
    /// <param name="values">The strings</param>
    /// <returns>The JSON array</returns>
    internal static string JsonStrings(IEnumerable<string> values) => $"[{string.Join(',', values.Select(JsonString))}]";

    /// <summary>
    /// The JSON string of <paramref name="value"/>, escaping only quotes, backslashes and control characters: the
    /// analysis hash a client receives does not change with the JSON encoder
    /// </summary>
    /// <param name="value">The string</param>
    /// <returns>The JSON string, quoted</returns>
    internal static string JsonString(string value)
    {
        StringBuilder output = new StringBuilder(value.Length + 2).Append('"');
        foreach (char character in value)
        {
            switch (character)
            {
                case '"':
                    output.Append("\\\"");
                    break;
                case '\\':
                    output.Append("\\\\");
                    break;
                case '\b':
                    output.Append("\\b");
                    break;
                case '\f':
                    output.Append("\\f");
                    break;
                case '\n':
                    output.Append("\\n");
                    break;
                case '\r':
                    output.Append("\\r");
                    break;
                case '\t':
                    output.Append("\\t");
                    break;
                default:
                    if (character < ' ')
                    {
                        output.Append($"\\u{(int)character:x4}");
                    }
                    else
                    {
                        output.Append(character);
                    }

                    break;
            }
        }

        return output.Append('"').ToString();
    }

    /// <summary>
    /// The highest steady-state gain of the chain, in dB: for each output, the sum of the magnitudes of the inputs
    /// that feed it, at its worst frequency from DC to Nyquist. The headroom and the padding do not count.
    /// <paramref name="key"/> identifies the chain with its bound impulses and engine; the result is cached under it.
    /// </summary>
    /// <param name="chain">The compiled chain, with its impulses bound</param>
    /// <param name="key">The key of the chain in the cache</param>
    /// <param name="cancellation">Cancels the computation</param>
    /// <returns>The peak gain, in dB</returns>
    /// <exception cref="InvalidOperationException">The response cannot be computed</exception>
    internal async Task<double> PeakGainDbAsync(CompiledChain chain, string key, CancellationToken cancellation)
    {
        lock (this._peaks)
        {
            if (this._peaks.TryGetValue(key, out double known))
                return known;
        }

        DescribedEffects described = await this.DescribeAsync(
            chain.Stages.Where(stage => stage.Role is not StageRole.Pad && stage.Role is not StageRole.Headroom).SelectMany(stage => stage.Effects),
            chain,
            cancellation);
        List<Description> descriptions = described.Descriptions;
        int analysisLength = described.FftLength;
        int longest = descriptions.OfType<Description.Fir>()
            .Select(fir => fir.Routes.Max(route => route.Coefficients.Length))
            .DefaultIfEmpty(0)
            .Max();

        // A FIR longer than half the transform is zero padded to twice its length, so that the bins sample its
        // response between the bins of the shorter one, which stay among them
        int padding = longest > analysisLength / 2 ? 2 : 1;
        int fftLength = analysisLength * padding;
        double rate = chain.RateHz;
        double nyquist = rate / 2.0;

        // A log grid from 1 Hz with PeakPointsPerOctave points, DC, Nyquist and the centre of every equalizer,
        // where a narrow peak lies
        double octaves = Math.Log2(nyquist);
        int points = (int)Math.Ceiling(octaves * PeakPointsPerOctave);
        List<double> frequency = [0.0, nyquist];
        frequency.AddRange(Enumerable.Range(0, points + 1).Select(index => Math.Pow(2.0, octaves * index / points)));
        frequency.AddRange(chain.Stages
            .Where(stage => stage.Effects.Count > 0)
            .Select(stage => stage.Role)
            .OfType<StageRole.Of>()
            .Select(role => role.Element)
            .OfType<EqElement>()
            .Select(eq => eq.FrequencyHz));

        // On these points the FIR spectra take the nearest bin
        List<BinBlock> bins = new List<BinBlock>(frequency.Count);
        foreach (double hz in frequency)
        {
            int bin = (int)Math.Clamp(Math.Round(hz * analysisLength / rate, MidpointRounding.AwayFromZero), 0.0, analysisLength / 2) * padding;
            bins.Add(new BinBlock(bin, bin));
        }

        // Every bin of the FIR spectra counts, alone or in a block that takes its largest value; the other effects
        // are evaluated at the centre
        if (longest > 0)
        {
            int count = fftLength / 2 + 1;
            int width = (count + PeakFirPoints - 1) / PeakFirPoints;
            for (int first = 0; first < count; first += width)
            {
                int last = Math.Min(first + width - 1, count - 1);
                frequency.Add((first + last) / 2.0 * rate / fftLength);
                bins.Add(new BinBlock(first, last));
            }
        }

        List<Transfer> transfers = await Task.Run(
            () => Evaluate(descriptions, chain.Channels, bins, frequency, chain.RateHz, fftLength, cancellation),
            CancellationToken.None);
        double peak = 0.0;
        for (int output = 1; output <= chain.Channels; output++)
        {
            List<Transfer> feeding = transfers.Where(transfer => transfer.OutputChannel == output).ToList();
            for (int point = 0; point < (feeding.FirstOrDefault()?.Real.Count ?? 0); point++)
            {
                double sum = 0.0;
                foreach (Transfer transfer in feeding)
                {
                    sum += double.Hypot(transfer.Real[point], transfer.Imaginary[point]);
                }

                peak = Math.Max(peak, sum);
            }
        }

        if (peak == 0.0)
            throw new InvalidOperationException("the chain has no output");

        peak = 20.0 * Math.Log10(peak);
        lock (this._peaks)
        {
            if (this._peaks.Count >= PeakCacheEntries)
                this._peaks.Clear();

            this._peaks[key] = peak;
        }

        return peak;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Registers a request for the analysis under <paramref name="key"/>
    /// </summary>
    /// <param name="key">The key of the analysis</param>
    /// <returns>The lock that the requests for the same analysis share</returns>
    private SemaphoreSlim JoinInflight(string key)
    {
        lock (this._inflight)
        {
            if (!this._inflight.TryGetValue(key, out InflightAnalysis? entry))
            {
                entry = new InflightAnalysis();
                this._inflight[key] = entry;
            }

            entry.Users++;
            return entry.Lock;
        }
    }

    /// <summary>
    /// Unregisters a request for the analysis under <paramref name="key"/>; the last one removes its lock
    /// </summary>
    /// <param name="key">The key of the analysis</param>
    private void LeaveInflight(string key)
    {
        lock (this._inflight)
        {
            InflightAnalysis entry = this._inflight[key];
            entry.Users--;
            if (entry.Users == 0)
                this._inflight.Remove(key);
        }
    }

    /// <summary>
    /// The cached analysis under <paramref name="key"/>, which becomes the most recently used
    /// </summary>
    /// <param name="key">The key of the analysis</param>
    /// <returns>The analysis; <see langword="null"/> when it is not cached</returns>
    private Analysis? TakeCached(string key)
    {
        lock (this._cache)
        {
            LinkedListNode<CacheEntry>? cached = this.FindCached(key);
            if (cached is null)
                return null;

            this._cache.Remove(cached);
            this._cache.AddLast(cached);
            return cached.Value.Analysis;
        }
    }

    /// <summary>
    /// Caches <paramref name="analysis"/> under <paramref name="key"/>, evicting the least recently used analyses to
    /// stay within the limit. One MiB covers the memory of 4 transfers at 1024 points with their strings and key; the
    /// serialized size is added as a margin.
    /// </summary>
    /// <param name="key">The key of the analysis</param>
    /// <param name="analysis">The analysis</param>
    private void StoreCached(string key, Analysis analysis)
    {
        int charge = 1024 * 1024 + JsonSerializer.SerializeToUtf8Bytes(analysis, EngineJsonContext.Relaxed.Analysis).Length;
        if (charge > CacheLimit)
            return;

        lock (this._cache)
        {
            LinkedListNode<CacheEntry>? replaced = this.FindCached(key);
            if (replaced is not null)
            {
                this._cacheBytes -= replaced.Value.Charge;
                this._cache.Remove(replaced);
            }

            while (this._cacheBytes + charge > CacheLimit && this._cache.First is LinkedListNode<CacheEntry> oldest)
            {
                this._cacheBytes -= oldest.Value.Charge;
                this._cache.RemoveFirst();
            }

            this._cacheBytes += charge;
            this._cache.AddLast(new CacheEntry(key, analysis, charge));
        }
    }

    /// <summary>
    /// The response of <paramref name="chain"/> on <paramref name="grid"/>
    /// </summary>
    /// <param name="chain">The chain, its impulse files bound</param>
    /// <param name="scope">What the analysis covers</param>
    /// <param name="grid">The requested frequencies</param>
    /// <param name="analysisHash">Identity of the analysed chain</param>
    /// <param name="fingerprint">The engine that exports the filter coefficients</param>
    /// <param name="cancellation">Stops the analysis</param>
    /// <returns>The analysis</returns>
    /// <exception cref="InvalidOperationException">The grid is invalid, or the response cannot be computed</exception>
    private async Task<Analysis> ComputeAnalysisAsync(
        CompiledChain chain,
        Scope scope,
        Grid grid,
        string analysisHash,
        string fingerprint,
        CancellationToken cancellation)
    {
        if (!grid.Valid())
            throw new InvalidOperationException("grid requires 0 < minimum_hz < maximum_hz and 2 to 1024 points");

        if (grid.MaximumHz > chain.RateHz / 2.0)
            throw new InvalidOperationException("grid maximum_hz exceeds the Nyquist frequency of the analysis rate");

        DescribedEffects described = await this.DescribeAsync(chain.Stages.SelectMany(stage => stage.Effects), chain, cancellation);
        GridSampling sampling = GridBins(grid, chain.RateHz, described.FftLength);
        List<BinBlock> blocks = sampling.Bins.Select(bin => new BinBlock(bin, bin)).ToList();
        List<Transfer> transfers = await Task.Run(
            () => Evaluate(described.Descriptions, chain.Channels, blocks, sampling.Frequencies, chain.RateHz, described.FftLength, cancellation),
            CancellationToken.None);
        if (cancellation.IsCancellationRequested)
            throw new InvalidOperationException("response analysis cancelled");

        return new Analysis(
            scope,
            chain.RateHz,
            sampling.Frequencies,
            transfers,
            analysisHash,
            new Method("compiled_coefficients", fingerprint, "reported_fft_bins"));
    }

    /// <summary>
    /// The cached analysis under <paramref name="key"/>; the caller holds the lock of the cache
    /// </summary>
    /// <param name="key">The key of the analysis</param>
    /// <returns>The node of the analysis; <see langword="null"/> when it is not cached</returns>
    private LinkedListNode<CacheEntry>? FindCached(string key)
    {
        for (LinkedListNode<CacheEntry>? node = this._cache.First; node is not null; node = node.Next)
        {
            if (node.Value.Key == key)
                return node;
        }

        return null;
    }

    /// <summary>
    /// The linear description of each effect, with the FFT length that holds the longest FIR
    /// </summary>
    /// <param name="effects">The SoX effects with their arguments</param>
    /// <param name="chain">The compiled chain the effects belong to</param>
    /// <param name="cancellation">Cancels the description</param>
    /// <returns>The descriptions, the padding left out, and the FFT length</returns>
    /// <exception cref="InvalidOperationException">An effect has no linear description, or it cannot be read</exception>
    private async Task<DescribedEffects> DescribeAsync(
        IEnumerable<List<string>> effects,
        CompiledChain chain,
        CancellationToken cancellation)
    {
        List<Description> descriptions = new List<Description>();
        int longest = 1;
        foreach (List<string> arguments in effects)
        {
            if (cancellation.IsCancellationRequested)
                throw new InvalidOperationException("response analysis cancelled");

            if (arguments[0] == "pad")
                continue;

            Description description = await this.DescribeEffectAsync(arguments, chain, cancellation);
            if (description is Description.Fir fir)
            {
                foreach (FirRoute route in fir.Routes)
                    longest = Math.Max(longest, route.Coefficients.Length);
            }

            descriptions.Add(description);
        }

        return new DescribedEffects(descriptions, (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(longest, MinFft)));
    }

    /// <summary>
    /// The linear description of one effect other than the padding
    /// </summary>
    /// <param name="arguments">The effect name followed by its arguments</param>
    /// <param name="chain">The chain the effect belongs to</param>
    /// <param name="cancellation">Stops the reading of the coefficients</param>
    /// <returns>The description</returns>
    /// <exception cref="InvalidOperationException">The effect has no linear description, or it cannot be read</exception>
    private async Task<Description> DescribeEffectAsync(List<string> arguments, CompiledChain chain, CancellationToken cancellation)
    {
        uint rate = chain.RateHz;
        switch (arguments[0])
        {
            case "gain":
                return new Description.Gain(Math.Pow(10.0, Parse(arguments[1]) / 20.0));
            case "remix":
                return new Description.Remix(Remix(arguments.Skip(2)));
            case "delay":
            {
                // A position is in samples with an `s` suffix, in seconds otherwise
                double[] samples = new double[arguments.Count - 1];
                for (int index = 1; index < arguments.Count; index++)
                {
                    string value = arguments[index];
                    if (value.EndsWith('s'))
                    {
                        samples[index - 1] = Parse(value.Substring(0, value.Length - 1));
                    }
                    else
                    {
                        samples[index - 1] = Math.Floor(Parse(value) * rate + 0.5);
                    }
                }

                return new Description.Delay(samples);
            }
            case "fir":
                return await this.DescribeFirAsync(arguments, cancellation);
            case "firfit":
            {
                string curve = await PlotCoefficientsAsync(this._library.Engine.Path, rate, chain.Channels, arguments, this._logger, cancellation)
                    ?? throw new InvalidOperationException("SoX did not export response coefficients");
                double[] taps = ParsePlot(curve, rate).B;

                // The curve filters every channel in place
                List<FirRoute> routes = new List<FirRoute>(chain.Channels);
                for (int channel = 1; channel <= chain.Channels; channel++)
                    routes.Add(new FirRoute(channel, taps));
                return new Description.Fir(routes);
            }
            case "equalizer":
            case "bass":
            case "treble":
            case "lowpass":
            case "highpass":
            case "bandreject":
            case "allpass":
            case "biquad":
                return await this.DescribeFilterAsync(arguments, chain, cancellation);
            case "crossfeed":
                if (arguments.Count < 2)
                    throw new InvalidOperationException("crossfeed lacks its cutoff");

                if (arguments.Count < 3)
                    throw new InvalidOperationException("crossfeed lacks its feed");

                return new Description.Crossfeed(Parse(arguments[1]), Parse(arguments[2]), rate);
            default:
                throw new InvalidOperationException($"effect {arguments[0]} has no supported linear coefficient representation");
        }
    }

    /// <summary>
    /// The description of a <c>fir</c> effect: the coefficients of the file of each branch
    /// </summary>
    /// <param name="arguments">The effect name followed by its <c>branch=file</c> arguments</param>
    /// <param name="cancellation">Stops the reading of the coefficients</param>
    /// <returns>The description</returns>
    /// <exception cref="InvalidOperationException">An argument is malformed, or its file cannot be read</exception>
    private async Task<Description.Fir> DescribeFirAsync(List<string> arguments, CancellationToken cancellation)
    {
        List<FirRoute> routes = new List<FirRoute>();
        foreach (string argument in arguments.Skip(1))
        {
            int separator = argument.IndexOf('=');
            if (separator < 0)
                throw new InvalidOperationException("FIR argument lacks its branch");

            if (cancellation.IsCancellationRequested)
                throw new InvalidOperationException("response analysis cancelled");

            double[] coefficients;
            try
            {
                coefficients = await this._library.Storage.ReadCoefficientsAsync(argument.Substring(separator + 1));
            }
            catch (EngineError)
            {
                throw new InvalidOperationException("the FIR coefficients could not be read");
            }

            if (!int.TryParse(argument.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out int branch))
                throw new InvalidOperationException("invalid FIR branch");

            routes.Add(new FirRoute(branch, coefficients));
        }

        return new Description.Fir(routes);
    }

    /// <summary>
    /// The description of a biquad effect, from the coefficients SoX exports, on the channels its selector lists
    /// </summary>
    /// <param name="arguments">The effect name followed by its arguments</param>
    /// <param name="chain">The chain the effect belongs to</param>
    /// <param name="cancellation">Stops the export</param>
    /// <returns>The description</returns>
    /// <exception cref="InvalidOperationException">The coefficients cannot be exported, or the selector is malformed</exception>
    private async Task<Description> DescribeFilterAsync(List<string> arguments, CompiledChain chain, CancellationToken cancellation)
    {
        string? output = await PlotCoefficientsAsync(this._library.Engine.Path, chain.RateHz, chain.Channels, arguments, this._logger, cancellation);
        bool selector = arguments.Count > 1 && arguments[1].StartsWith(ChannelsPrefix, StringComparison.Ordinal);
        if (output is null)
        {
            // A shelf or peak at 0 dB is a null effect that exports no coefficients
            if (arguments[0] == "equalizer" || arguments[0] == "bass" || arguments[0] == "treble")
            {
                int first = selector ? 2 : 1;
                int gain = arguments[0] == "equalizer" ? first + 2 : first;
                if (gain >= arguments.Count)
                    throw new InvalidOperationException("missing gain for response analysis");

                if (Parse(arguments[gain]) == 0.0)
                    return new Description.Gain(1.0);
            }

            throw new InvalidOperationException("SoX did not export response coefficients");
        }

        PlotCoefficients coefficients = ParsePlot(output, chain.RateHz);
        List<int>? channels = null;
        if (selector)
        {
            channels = new List<int>();
            foreach (string channel in arguments[1].Substring(ChannelsPrefix.Length).Split(','))
            {
                if (!int.TryParse(channel, NumberStyles.None, CultureInfo.InvariantCulture, out int selected))
                    throw new InvalidOperationException("invalid filter channel selector");

                channels.Add(selected);
            }
        }

        return new Description.Iir(coefficients.B, coefficients.A, channels);
    }

    /// <summary>
    /// Runs <paramref name="effect"/> in SoX plot mode and returns the exported coefficients, or
    /// <see langword="null"/> when the effect exports none. Plot mode exits 2 after writing the coefficients, so the
    /// caller validates the whole output before accepting that status.
    /// </summary>
    /// <param name="sox">The path of the SoX executable</param>
    /// <param name="rate">The rate of the chain</param>
    /// <param name="channels">The channels of the chain</param>
    /// <param name="effect">The effect with its arguments</param>
    /// <param name="logger">The log of the run</param>
    /// <param name="cancellation">Cancels the export</param>
    /// <returns>The exported coefficients; <see langword="null"/> when the effect exports none</returns>
    /// <exception cref="InvalidOperationException">The export failed</exception>
    private static async Task<string?> PlotCoefficientsAsync(string sox, uint rate, ushort channels, List<string> effect, ILogger logger, CancellationToken cancellation)
    {
        using Process process = new Process
        {
            StartInfo = SoxEngine.StartInfo(
                sox,
                [
                    "--plot", "data", "-r", rate.ToString(), "-c", channels.ToString(), "-n", "-n", .. effect,
                    // A skipped effect leaves the null input unbounded unless we stop it
                    "trim", "0", "1s",
                ]),
        };
        try
        {
            process.Start();
        }
        catch (Exception error)
        {
            if (!(error is Win32Exception || error is IOException))
                throw;

            throw new InvalidOperationException($"start SoX coefficient export: {error.Message}");
        }
        SoxLog.Started(logger, process);

        process.StandardInput.Close();
        Task<byte[]> output = SoxEngine.ReadAtMostAsync(process.StandardOutput.BaseStream, ExportLimit + 1);
        Task<byte[]> diagnostics = SoxEngine.ReadAtMostAsync(process.StandardError.BaseStream, SoxEngine.DiagnosticsLimit + 1);
        bool exited = true;
        try
        {
            await process.WaitForExitAsync(cancellation).WaitAsync(s_exportTimeout, cancellation);
        }
        catch (Exception exception)
        {
            if (!(exception is TimeoutException || exception is OperationCanceledException))
                throw;

            exited = false;
            try
            {
                process.Kill();
            }
            catch (InvalidOperationException)
            {
                // The process exited in the meantime
            }
            catch (Win32Exception)
            {
                // The process exited in the meantime
            }
        }

        // The reaping of the process and the end of its output share one budget
        byte[] stdout;
        byte[] stderr;
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(), output, diagnostics).WaitAsync(s_cleanupBudget);
            stdout = await output;
            stderr = await diagnostics;
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("SoX coefficient cleanup exceeded the process cleanup budget");
        }
        catch (IOException error)
        {
            throw new InvalidOperationException($"read SoX coefficients: {error.Message}");
        }

        if (!exited)
            throw new InvalidOperationException("SoX coefficient analysis cancelled or timed out");

        if (stdout.Length > ExportLimit || stderr.Length > SoxEngine.DiagnosticsLimit)
            throw new InvalidOperationException("SoX coefficient output exceeded its bound");

        string report = Encoding.UTF8.GetString(stderr);
        if (process.ExitCode != 0 && process.ExitCode != 2)
        {
            SoxLog.Failed(logger, process.Id, process.ExitCode, report.Trim());
            throw new InvalidOperationException($"SoX coefficient export failed: {report}");
        }
        // Plot mode exits 2 after writing the coefficients
        SoxLog.Exited(logger, process.Id, process.ExitCode, report.Trim());

        if (ImpulseStorage.Lines(report).Any(line => line.Contains("FAIL", StringComparison.Ordinal)))
            throw new InvalidOperationException($"SoX rejected coefficient analysis: {report}");

        if (process.ExitCode == 0 && stdout.Length == 0)
            return null;

        try
        {
            return new UTF8Encoding(false, true).GetString(stdout);
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidOperationException("SoX coefficients are not UTF-8");
        }
    }

    /// <summary>
    /// The transfer matrix holds, for each output channel and analysed frequency, the response to a unit excitation
    /// of every input channel
    /// </summary>
    /// <param name="descriptions">The linear description of each effect, in chain order</param>
    /// <param name="channels">The channels of the chain</param>
    /// <param name="bins">The blocks of FFT bins analysed</param>
    /// <param name="frequency">The frequency of each block</param>
    /// <param name="rate">The rate of the chain</param>
    /// <param name="fftLength">The FFT length</param>
    /// <param name="cancellation">Cancels the evaluation</param>
    /// <returns>The response of every input to every output</returns>
    /// <exception cref="InvalidOperationException">The chain cannot be evaluated</exception>
    private static List<Transfer> Evaluate(
        List<Description> descriptions,
        int channels,
        IReadOnlyList<BinBlock> bins,
        IReadOnlyList<double> frequency,
        uint rate,
        int fftLength,
        CancellationToken cancellation)
    {
        // Each channel starts as the unit excitation of itself
        List<Complex[][]> matrix = new List<Complex[][]>(channels);
        for (int output = 0; output < channels; output++)
        {
            Complex[][] row = new Complex[bins.Count][];
            for (int index = 0; index < bins.Count; index++)
            {
                row[index] = new Complex[channels];
                row[index][output] = new Complex(1.0, 0.0);
            }

            matrix.Add(row);
        }

        foreach (Description description in descriptions)
        {
            if (cancellation.IsCancellationRequested)
                throw new InvalidOperationException("response analysis cancelled");

            switch (description)
            {
                case Description.Gain gain:
                    ApplyGain(matrix, gain);
                    break;
                case Description.Remix remix:
                    matrix = ApplyRemix(matrix, remix, bins.Count, channels);
                    break;
                case Description.Delay delay:
                    ApplyDelay(matrix, delay, frequency, rate);
                    break;
                case Description.Iir iir:
                    ApplyIir(matrix, iir, frequency, rate);
                    break;
                case Description.Crossfeed crossfeed:
                    ApplyCrossfeed(matrix, crossfeed, frequency, rate);
                    break;
                case Description.Fir fir:
                    ApplyFir(matrix, fir, bins, fftLength, cancellation);
                    break;
            }
        }

        if (matrix.Count != channels)
            throw new InvalidOperationException("the chain must end with the channels it started with");

        List<Transfer> result = new List<Transfer>(channels * channels);
        for (int output = 0; output < channels; output++)
        {
            for (int input = 0; input < channels; input++)
            {
                Transfer transfer = new Transfer((ushort)(input + 1), (ushort)(output + 1), [], [], [], []);
                foreach (Complex[] point in matrix[output])
                {
                    Complex value = point[input];
                    if (!double.IsFinite(value.Real) || !double.IsFinite(value.Imaginary))
                        throw new InvalidOperationException("response contains a nonfinite value");

                    transfer.Real.Add(value.Real);
                    transfer.Imaginary.Add(value.Imaginary);
                    double magnitude = double.Hypot(value.Real, value.Imaginary);
                    transfer.MagnitudeDb.Add(magnitude == 0.0 ? null : 20.0 * Math.Log10(magnitude));
                    transfer.PhaseRad.Add(Math.Atan2(value.Imaginary, value.Real));
                }

                result.Add(transfer);
            }
        }

        return result;
    }

    /// <summary>
    /// Scales every point of <paramref name="matrix"/> by the factor of <paramref name="gain"/>
    /// </summary>
    /// <param name="matrix">The responses by channel, point and excitation</param>
    /// <param name="gain">The gain</param>
    private static void ApplyGain(List<Complex[][]> matrix, Description.Gain gain)
    {
        foreach (Complex[][] row in matrix)
        {
            foreach (Complex[] point in row)
            {
                for (int index = 0; index < point.Length; index++)
                    point[index] = new Complex(point[index].Real * gain.Factor, point[index].Imaginary * gain.Factor);
            }
        }
    }

    /// <summary>
    /// The responses of the outputs of <paramref name="remix"/>, each the weighted sum of its inputs
    /// </summary>
    /// <param name="matrix">The responses by channel, point and excitation</param>
    /// <param name="remix">The remix</param>
    /// <param name="points">The analysed points</param>
    /// <param name="channels">The excitations, one per input channel of the chain</param>
    /// <returns>The responses by output channel of the remix</returns>
    /// <exception cref="InvalidOperationException">The remix refers to a missing input channel</exception>
    private static List<Complex[][]> ApplyRemix(List<Complex[][]> matrix, Description.Remix remix, int points, int channels)
    {
        List<Complex[][]> remixed = new List<Complex[][]>(remix.Outputs.Count);
        for (int output = 0; output < remix.Outputs.Count; output++)
        {
            Complex[][] row = new Complex[points][];
            for (int index = 0; index < points; index++)
                row[index] = new Complex[channels];
            remixed.Add(row);
        }

        for (int output = 0; output < remix.Outputs.Count; output++)
        {
            foreach (RemixInput input in remix.Outputs[output])
            {
                if (input.Input >= matrix.Count)
                    throw new InvalidOperationException("remix refers to a missing input channel");

                for (int index = 0; index < points; index++)
                {
                    for (int excitation = 0; excitation < channels; excitation++)
                    {
                        Complex value = matrix[input.Input][index][excitation];
                        remixed[output][index][excitation] += new Complex(value.Real * input.Weight, value.Imaginary * input.Weight);
                    }
                }
            }
        }

        return remixed;
    }

    /// <summary>
    /// Delays each channel of <paramref name="matrix"/> by its samples in <paramref name="delay"/>
    /// </summary>
    /// <param name="matrix">The responses by channel, point and excitation</param>
    /// <param name="delay">The delay</param>
    /// <param name="frequency">The frequency of each point</param>
    /// <param name="rate">The rate of the chain</param>
    private static void ApplyDelay(List<Complex[][]> matrix, Description.Delay delay, IReadOnlyList<double> frequency, uint rate)
    {
        for (int channel = 0; channel < matrix.Count; channel++)
        {
            double samples = channel < delay.Samples.Length ? delay.Samples[channel] : 0.0;
            for (int index = 0; index < matrix[channel].Length; index++)
            {
                Complex factor = Complex.FromPolarCoordinates(1.0, -Math.Tau * frequency[index] * samples / rate);
                Complex[] point = matrix[channel][index];
                for (int excitation = 0; excitation < point.Length; excitation++)
                    point[excitation] *= factor;
            }
        }
    }

    /// <summary>
    /// Filters the selected channels of <paramref name="matrix"/> with the biquad <paramref name="iir"/>
    /// </summary>
    /// <param name="matrix">The responses by channel, point and excitation</param>
    /// <param name="iir">The biquad</param>
    /// <param name="frequency">The frequency of each point</param>
    /// <param name="rate">The rate of the chain</param>
    /// <exception cref="InvalidOperationException">The selector refers to a missing channel, or the response is singular</exception>
    private static void ApplyIir(List<Complex[][]> matrix, Description.Iir iir, IReadOnlyList<double> frequency, uint rate)
    {
        if (iir.Channels is not null && iir.Channels.Any(only => only == 0 || only > matrix.Count))
            throw new InvalidOperationException("filter selector references a missing channel");

        for (int index = 0; index < frequency.Count; index++)
        {
            Complex z = Complex.FromPolarCoordinates(1.0, -Math.Tau * frequency[index] / rate);
            Complex denominator = Polynomial(iir.A, z);
            if (denominator.Real * denominator.Real + denominator.Imaginary * denominator.Imaginary == 0.0)
                throw new InvalidOperationException("IIR response has a singular denominator");

            Complex response = Divide(Polynomial(iir.B, z), denominator);
            for (int output = 0; output < matrix.Count; output++)
            {
                if (iir.Channels is not null && !iir.Channels.Contains(output + 1))
                    continue;

                Complex[] point = matrix[output][index];
                for (int excitation = 0; excitation < point.Length; excitation++)
                    point[excitation] *= response;
            }
        }
    }

    /// <summary>
    /// Mixes the two channels of <paramref name="matrix"/> through the direct and crossed paths of
    /// <paramref name="crossfeed"/>
    /// </summary>
    /// <param name="matrix">The responses by channel, point and excitation</param>
    /// <param name="crossfeed">The crossfeed</param>
    /// <param name="frequency">The frequency of each point</param>
    /// <param name="rate">The rate of the chain</param>
    /// <exception cref="InvalidOperationException">The stream is not stereo</exception>
    private static void ApplyCrossfeed(List<Complex[][]> matrix, Description.Crossfeed crossfeed, IReadOnlyList<double> frequency, uint rate)
    {
        if (matrix.Count != 2)
            throw new InvalidOperationException("a crossfeed requires a stereo stream");

        for (int index = 0; index < frequency.Count; index++)
        {
            Complex z = Complex.FromPolarCoordinates(1.0, -Math.Tau * frequency[index] / rate);

            // Direct and crossed responses at z⁻¹
            Complex direct = Divide(
                new Complex(crossfeed.A0Hi + crossfeed.A1Hi * z.Real, crossfeed.A1Hi * z.Imaginary),
                new Complex(1.0 - crossfeed.B1Hi * z.Real, 0.0 - crossfeed.B1Hi * z.Imaginary));
            direct = new Complex(direct.Real * crossfeed.Scale, direct.Imaginary * crossfeed.Scale);
            Complex crossed = Divide(
                new Complex(crossfeed.A0Lo, 0.0),
                new Complex(1.0 - crossfeed.B1Lo * z.Real, 0.0 - crossfeed.B1Lo * z.Imaginary));
            crossed = new Complex(crossed.Real * crossfeed.Scale, crossed.Imaginary * crossfeed.Scale);
            Complex[] left = matrix[0][index];
            Complex[] right = matrix[1][index];
            for (int excitation = 0; excitation < left.Length; excitation++)
            {
                Complex mixedLeft = direct * left[excitation] + crossed * right[excitation];
                Complex mixedRight = direct * right[excitation] + crossed * left[excitation];
                left[excitation] = mixedLeft;
                right[excitation] = mixedRight;
            }
        }
    }

    /// <summary>
    /// Filters each branch of <paramref name="matrix"/> with its coefficients in <paramref name="fir"/>
    /// </summary>
    /// <param name="matrix">The responses by channel, point and excitation</param>
    /// <param name="fir">The FIR bank</param>
    /// <param name="bins">The FFT bins of each point</param>
    /// <param name="fftLength">The length of the transform</param>
    /// <param name="cancellation">Stops the evaluation</param>
    /// <exception cref="InvalidOperationException">A branch refers to a missing channel, or the evaluation is cancelled</exception>
    private static void ApplyFir(List<Complex[][]> matrix, Description.Fir fir, IReadOnlyList<BinBlock> bins, int fftLength, CancellationToken cancellation)
    {
        foreach (FirRoute route in fir.Routes)
        {
            if (cancellation.IsCancellationRequested)
                throw new InvalidOperationException("response analysis cancelled");

            if (route.Branch < 1 || route.Branch > matrix.Count)
                throw new InvalidOperationException("FIR branch references a missing channel");

            List<Complex> spectrum = FirSpectrum(route.Coefficients, bins, fftLength);
            Complex[][] row = matrix[route.Branch - 1];
            for (int index = 0; index < row.Length; index++)
            {
                for (int excitation = 0; excitation < row[index].Length; excitation++)
                    row[index][excitation] *= spectrum[index];
            }
        }
    }

    /// <summary>
    /// Decodes the SoX data export of one filter, requiring exact dimensions and nothing else in the output
    /// </summary>
    /// <param name="output">The output of the export</param>
    /// <param name="rate">The rate the export must state</param>
    /// <returns>The coefficients of the filter</returns>
    /// <exception cref="InvalidOperationException">The export is malformed</exception>
    private static PlotCoefficients ParsePlot(string output, uint rate)
    {
        List<string> lines = ImpulseStorage.Lines(output).Select(line => line.Trim()).ToList();
        if (!lines.Any(line => line.StartsWith(EffectHeader, StringComparison.Ordinal)))
            throw new InvalidOperationException("SoX coefficient export lacks effect identity");

        bool isIir = lines.Contains("# IIR filter");
        bool isFir = lines.Contains("# FIR filter");
        if (isIir == isFir
            || !lines[0].StartsWith(EffectHeader, StringComparison.Ordinal)
            || lines.ElementAtOrDefault(1) != (isIir ? "# IIR filter" : "# FIR filter"))
        {
            throw new InvalidOperationException("SoX coefficient export lacks one filter type");
        }

        string rateLine = lines.FirstOrDefault(line => line.StartsWith(RateHeader, StringComparison.Ordinal))
            ?? throw new InvalidOperationException("SoX coefficient export lacks rate");
        if (Parse(rateLine.Substring(RateHeader.Length)) != rate)
            throw new InvalidOperationException("SoX coefficient rate differs from resolved stage");

        int index = lines.IndexOf("# name: b");
        if (index < 0)
            throw new InvalidOperationException("SoX coefficient export lacks b matrix");

        if (index != 3)
            throw new InvalidOperationException("unexpected SoX coefficient preamble");

        double[] b = ReadMatrix(lines, "b", ref index);
        double[] a = isIir ? ReadMatrix(lines, "a", ref index) : [1.0];
        if (index != lines.Count || (isIir && (a.Length != 3 || b.Length != 3 || a[0] != 1.0)))
            throw new InvalidOperationException("invalid trailing SoX coefficient payload");

        return new PlotCoefficients(b, a);
    }

    /// <summary>
    /// Reads the matrix <paramref name="name"/> that starts at <paramref name="index"/> of the export
    /// <paramref name="lines"/> and moves <paramref name="index"/> past it
    /// </summary>
    /// <param name="lines">The trimmed lines of the export</param>
    /// <param name="name">The name of the matrix</param>
    /// <param name="index">The line the matrix starts at; on return, the line after it</param>
    /// <returns>The values of the matrix</returns>
    /// <exception cref="InvalidOperationException">The matrix is malformed</exception>
    private static double[] ReadMatrix(List<string> lines, string name, ref int index)
    {
        if (lines.ElementAtOrDefault(index) != $"# name: {name}" || lines.ElementAtOrDefault(index + 1) != "# type: matrix")
            throw new InvalidOperationException("invalid SoX coefficient matrix header");

        string? rowsLine = lines.ElementAtOrDefault(index + 2);
        if (rowsLine is null || !rowsLine.StartsWith(RowsHeader, StringComparison.Ordinal))
            throw new InvalidOperationException("SoX coefficient rows missing");

        if (!int.TryParse(rowsLine.Substring(RowsHeader.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int count))
            throw new InvalidOperationException("invalid digit found in string");

        if (count == 0 || count > ImpulseLibrary.MaxVariantTaps || lines.ElementAtOrDefault(index + 3) != "# columns: 1")
            throw new InvalidOperationException("invalid SoX coefficient matrix dimensions");

        index += 4;
        if (index + count > lines.Count)
            throw new InvalidOperationException("truncated SoX coefficient matrix");

        double[] values = lines.GetRange(index, count).Select(Parse).ToArray();
        index += count;
        return values;
    }

    /// <summary>
    /// The channel expressions of a manual (<c>-m</c>) remix: each output lists its inputs from 0, optionally with
    /// a <c>v</c> (linear), <c>p</c> (dB) or <c>i</c> (inverted dB) gain
    /// </summary>
    /// <param name="specifications">The channel expression of each output</param>
    /// <returns>The inputs of each output</returns>
    /// <exception cref="InvalidOperationException">An expression is malformed</exception>
    private static List<List<RemixInput>> Remix(IEnumerable<string> specifications)
    {
        List<List<RemixInput>> result = new List<List<RemixInput>>();
        foreach (string specification in specifications)
        {
            List<RemixInput> inputs = new List<RemixInput>();
            result.Add(inputs);
            if (specification == "0")
                continue;

            foreach (string input in specification.Split(','))
            {
                int split = input.IndexOfAny(['v', 'p', 'i']);
                string selector = split < 0 ? input : input.Substring(0, split);
                double multiplier = 1.0;
                if (split >= 0)
                {
                    double value = Parse(input.Substring(split + 1));
                    switch (input[split])
                    {
                        case 'v':
                            multiplier = value;
                            break;
                        case 'i':
                            multiplier = -Math.Pow(10.0, value / 20.0);
                            break;
                        default:
                            multiplier = Math.Pow(10.0, value / 20.0);
                            break;
                    }
                }

                int dash = selector.IndexOf('-');
                string firstText = dash < 0 ? selector : selector.Substring(0, dash);
                string lastText = dash < 0 ? selector : selector.Substring(dash + 1);
                if (!int.TryParse(firstText, NumberStyles.None, CultureInfo.InvariantCulture, out int first)
                    || !int.TryParse(lastText, NumberStyles.None, CultureInfo.InvariantCulture, out int last))
                {
                    throw new InvalidOperationException("invalid digit found in string");
                }

                if (first == 0 || last == 0)
                    throw new InvalidOperationException("remix channels start from 1");

                for (int channel = Math.Min(first, last); channel <= Math.Max(first, last); channel++)
                    inputs.Add(new RemixInput(channel - 1, multiplier));
            }
        }

        return result;
    }

    /// <summary>
    /// A finite number of an effect argument or of a coefficient export
    /// </summary>
    /// <param name="token">The text</param>
    /// <returns>The number</returns>
    /// <exception cref="InvalidOperationException">The text is not a finite number</exception>
    private static double Parse(string token)
    {
        if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            throw new InvalidOperationException("invalid coefficient or effect number");

        if (!double.IsFinite(value))
            throw new InvalidOperationException("coefficient must be finite");

        return value;
    }

    /// <summary>
    /// The value of the polynomial with <paramref name="coefficients"/> in <paramref name="z"/>, by Horner's rule
    /// </summary>
    /// <param name="coefficients">The coefficients, from the constant term</param>
    /// <param name="z">The point</param>
    /// <returns>The value</returns>
    private static Complex Polynomial(double[] coefficients, Complex z)
    {
        Complex sum = Complex.Zero;
        for (int index = coefficients.Length - 1; index >= 0; index--)
        {
            Complex product = sum * z;
            sum = new Complex(product.Real + coefficients[index], product.Imaginary);
        }

        return sum;
    }

    /// <summary>
    /// The quotient by the plain formula: the <see cref="Complex"/> operator scales the operands first, which changes
    /// the rounding
    /// </summary>
    /// <param name="left">The dividend</param>
    /// <param name="right">The divisor</param>
    /// <returns>The quotient</returns>
    private static Complex Divide(Complex left, Complex right)
    {
        double norm = right.Real * right.Real + right.Imaginary * right.Imaginary;
        return new Complex(
            (left.Real * right.Real + left.Imaginary * right.Imaginary) / norm,
            (left.Imaginary * right.Real - left.Real * right.Imaginary) / norm);
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// The linear description of one effect
    /// </summary>
    private abstract record Description
    {
        /// <summary>
        /// A gain by a linear factor
        /// </summary>
        /// <param name="Factor">The linear factor</param>
        public sealed record Gain(double Factor) : Description;

        /// <summary>
        /// For each output channel, its input channels from 0 with their weights
        /// </summary>
        /// <param name="Outputs">The input channels of each output channel</param>
        public sealed record Remix(List<List<RemixInput>> Outputs) : Description;

        /// <summary>
        /// A delay of each channel, in samples
        /// </summary>
        /// <param name="Samples">The delay of each channel, in samples</param>
        public sealed record Delay(double[] Samples) : Description;

        /// <summary>
        /// Each branch from 1 with its coefficients
        /// </summary>
        /// <param name="Routes">The branches</param>
        public sealed record Fir(List<FirRoute> Routes) : Description;

        /// <summary>
        /// A biquad; <paramref name="Channels"/> are the channels filtered, from 1, or every channel when absent
        /// </summary>
        /// <param name="B">The numerator coefficients</param>
        /// <param name="A">The denominator coefficients</param>
        /// <param name="Channels">The channels filtered, from 1</param>
        public sealed record Iir(double[] B, double[] A, List<int>? Channels) : Description;

        /// <summary>
        /// The bs2b crossfeed of Boris Mikhaylov, after libbs2b <c>init()</c> and <c>cross_feed_d()</c>: each output
        /// is its own channel through a first-order high boost plus the other channel through a first-order low
        /// pass, scaled back by <see cref="Scale"/>. The coefficients use the real rate.
        /// </summary>
        public sealed record Crossfeed : Description
        {
            #region Constructor

            /// <summary>
            /// The coefficients of the crossfeed at <paramref name="cutoffHz"/> and <paramref name="feedDb"/> for <paramref name="rate"/>
            /// </summary>
            /// <param name="cutoffHz">The cutoff frequency</param>
            /// <param name="feedDb">The crossfeed level, in dB</param>
            /// <param name="rate">The rate of the chain</param>
            public Crossfeed(double cutoffHz, double feedDb, uint rate)
            {
                double gbLo = feedDb * -5.0 / 6.0 - 3.0;
                double gbHi = feedDb / 6.0 - 3.0;
                double gLo = Math.Pow(10.0, gbLo / 20.0);
                double gHi = 1.0 - Math.Pow(10.0, gbHi / 20.0);
                double cutoffHi = cutoffHz * Math.Pow(2.0, (gbLo - 20.0 * Math.Log10(gHi)) / 12.0);
                double xLo = Math.Exp(-Math.Tau * cutoffHz / rate);
                double xHi = Math.Exp(-Math.Tau * cutoffHi / rate);
                this.A0Lo = gLo * (1.0 - xLo);
                this.B1Lo = xLo;
                this.A0Hi = 1.0 - gHi * (1.0 - xHi);
                this.A1Hi = -xHi;
                this.B1Hi = xHi;
                this.Scale = 1.0 / (1.0 - gHi + gLo);
            }

            #endregion

            #region Properties

            /// <summary>
            /// Numerator of the low pass
            /// </summary>
            public double A0Lo { get; }

            /// <summary>
            /// Pole of the low pass
            /// </summary>
            public double B1Lo { get; }

            /// <summary>
            /// Leading numerator coefficient of the high boost
            /// </summary>
            public double A0Hi { get; }

            /// <summary>
            /// Second numerator coefficient of the high boost
            /// </summary>
            public double A1Hi { get; }

            /// <summary>
            /// Pole of the high boost
            /// </summary>
            public double B1Hi { get; }

            /// <summary>
            /// The factor that scales both paths back
            /// </summary>
            public double Scale { get; }

            #endregion
        }
    }

    /// <summary>
    /// An input of a remix output
    /// </summary>
    /// <param name="Input">The input channel, from 0</param>
    /// <param name="Weight">The linear weight of the input</param>
    private sealed record RemixInput(int Input, double Weight);

    /// <summary>
    /// A branch of a FIR bank
    /// </summary>
    /// <param name="Branch">The branch, from 1</param>
    /// <param name="Coefficients">The coefficients it filters with</param>
    private sealed record FirRoute(int Branch, double[] Coefficients);

    /// <summary>
    /// The linear descriptions of a list of effects
    /// </summary>
    /// <param name="Descriptions">The description of each effect, the padding left out</param>
    /// <param name="FftLength">The FFT length that holds the longest FIR</param>
    private sealed record DescribedEffects(List<Description> Descriptions, int FftLength);

    /// <summary>
    /// The coefficients of a filter exported by SoX
    /// </summary>
    /// <param name="B">The numerator</param>
    /// <param name="A">The denominator; <c>[1]</c> for a FIR</param>
    private sealed record PlotCoefficients(double[] B, double[] A);

    /// <summary>
    /// A cached analysis
    /// </summary>
    /// <param name="Key">The key of the analysis</param>
    /// <param name="Analysis">The analysis</param>
    /// <param name="Charge">The bytes it is charged</param>
    private sealed record CacheEntry(string Key, Analysis Analysis, int Charge);

    /// <summary>
    /// The lock of an analysis in progress, with the requests that hold or wait for it
    /// </summary>
    private sealed class InflightAnalysis
    {
        /// <summary>
        /// The lock the requests for the analysis share
        /// </summary>
        public SemaphoreSlim Lock { get; } = new SemaphoreSlim(1);

        /// <summary>
        /// The requests that hold or wait for the lock
        /// </summary>
        public int Users { get; set; }
    }

    #endregion
}
