using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Profiles;
using LuxHPA.Common;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Engine.Impulses;

/// <summary>
/// The FIR impulse library: each impulse has a name, one variant per sample rate and a description of what every
/// channel of its files represents. The coefficients are private files under the data directory; the database
/// holds the catalog.
/// </summary>
public sealed class ImpulseLibrary : SqliteStore
{
    #region Constants

    /// <summary>
    /// Largest impulse file accepted for upload
    /// </summary>
    public const int MaxUploadBytes = 32 * 1024 * 1024;

    /// <summary>
    /// Most taps per channel of an uploaded file
    /// </summary>
    internal const int MaxUploadTaps = 262_144;

    /// <summary>
    /// Bound for every stored variant, generated ones included: a long impulse resampled to a much higher rate
    /// grows in proportion
    /// </summary>
    internal const int MaxVariantTaps = 1 << 23;

    /// <summary>
    /// Most variants an impulse holds
    /// </summary>
    private const int MaxVariants = 32;

    /// <summary>
    /// Largest absolute value of a coefficient
    /// </summary>
    internal const double MaxCoefficientAbs = 1_000_000.0;

    /// <summary>
    /// Longest impulse name, in characters
    /// </summary>
    private const int MaxNameCharacters = 128;

    /// <summary>
    /// Longest name of an uploaded file, in characters
    /// </summary>
    private const int MaxFilenameCharacters = 255;

    /// <summary>
    /// The query of the impulse rows; each caller adds its own condition and order
    /// </summary>
    private const string SelectImpulses = "SELECT impulse_key, name, channels, created_at FROM fir_impulses";

    #endregion

    #region Static fields

    /// <summary>
    /// The default channel description of each channel count an impulse file may have: one channel applies to every
    /// stream channel; two are the direct L→L and R→R paths; four are the matrix in the order L→L, L→R, R→L, R→R
    /// </summary>
    internal static readonly IReadOnlyDictionary<int, ChannelRole[]> DefaultChannelMaps = new Dictionary<int, ChannelRole[]>
    {
        [1] = [new ChannelRole.EveryChannel()],
        [2] = [new ChannelRole.Route(1, 1), new ChannelRole.Route(2, 2)],
        [4] = [new ChannelRole.Route(1, 1), new ChannelRole.Route(1, 2), new ChannelRole.Route(2, 1), new ChannelRole.Route(2, 2)],
    };

    /// <summary>
    /// Most channels of an impulse file: the largest count of <see cref="DefaultChannelMaps"/>
    /// </summary>
    internal static readonly int MaxFileChannels = DefaultChannelMaps.Keys.Max();

    #endregion

    #region Fields

    /// <summary>
    /// The engine that decodes uploads and whose jobs the library shares
    /// </summary>
    private readonly SoxEngine _engine;

    /// <summary>
    /// The log of the failures of the library
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// The leases of the impulses in use, by id; an entry nobody holds is removed
    /// </summary>
    private readonly Dictionary<string, ImpulseLock> _locks = new Dictionary<string, ImpulseLock>(StringComparer.Ordinal);

    #endregion

    #region Constructor

    /// <summary>
    /// The library of <paramref name="database"/>, with its files under <paramref name="dataDirectory"/>
    /// </summary>
    public ImpulseLibrary(SqliteDatabase database, string dataDirectory, SoxEngine engine, ILogger logger)
        : base(database)
    {
        this._engine = engine;
        this._logger = logger;
        this.Storage = new ImpulseStorage(dataDirectory, logger);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The paths an impulse filters in a stream of <paramref name="streamChannels"/> channels
    /// </summary>
    /// <exception cref="ArgumentException">A route goes beyond the stream</exception>
    internal static List<StreamRoute> StreamRoutes(IReadOnlyList<ChannelRole> map, ushort streamChannels)
    {
        List<StreamRoute> routes = new List<StreamRoute>();
        for (int index = 0; index < map.Count; index++)
        {
            ushort fileChannel = (ushort)(index + 1);
            switch (map[index])
            {
                case ChannelRole.EveryChannel:
                    routes.AddRange(Enumerable.Range(1, streamChannels)
                        .Select(channel => new StreamRoute((ushort)channel, (ushort)channel, fileChannel)));
                    break;
                case ChannelRole.Route(ushort input, ushort output):
                    if (input > streamChannels || output > streamChannels)
                        throw new ArgumentException($"file channel {fileChannel} routes {input}→{output}, beyond the {streamChannels} channels of the stream");
                    routes.Add(new StreamRoute(input, output, fileChannel));
                    break;
            }
        }
        return routes;
    }

    /// <summary>
    /// Creates an impulse from its first uploaded variant, with the default channel description for its channel count
    /// </summary>
    /// <exception cref="EngineError">The upload is invalid</exception>
    public async Task<FirImpulse> CreateAsync(string name, Upload upload, byte[] body, CancellationToken cancellation)
    {
        name = ValidateName(name);
        string filename = ValidateFilename(upload.Filename);
        DecodedImpulse decoded = await this.DecodeUploadAsync(upload, body, cancellation);
        IReadOnlyList<ChannelRole> channelMap = DefaultChannelMaps[decoded.Channels.Length];
        string id = Guid.NewGuid().ToString();
        StoredVariant stored;
        try
        {
            stored = await this.WriteVariantAsync(id, decoded.Channels);
        }
        catch
        {
            this.RemoveDirectory(id);
            throw;
        }
        try
        {
            await using SqliteConnection connection = await this.OpenAsync();
            await using SqliteTransaction transaction = connection.BeginTransaction();
            await using (SqliteCommand insert = Command(
                connection,
                transaction,
                "INSERT INTO fir_impulses (impulse_key, name, channels) VALUES ($id, $name, $channels)",
                new CommandParameter("$id", id),
                new CommandParameter("$name", name),
                new CommandParameter("$channels", (long)channelMap.Count)))
            {
                await insert.ExecuteNonQueryAsync();
            }
            await this.WriteChannelMapAsync(connection, transaction, id, channelMap);
            await InsertVariantAsync(connection, transaction, id, decoded.SampleRateHz, stored, new VariantOrigin.Uploaded(filename));
            await transaction.CommitAsync();
        }
        catch
        {
            this.RemoveDirectory(id);
            throw;
        }
        return await this.GetAsync(id);
    }

    /// <summary>
    /// Adds an uploaded variant at a rate the impulse does not have yet
    /// </summary>
    /// <exception cref="EngineError">The upload is invalid, or the impulse cannot take it</exception>
    public async Task<FirImpulse> AddVariantAsync(string id, Upload upload, byte[] body, CancellationToken cancellation)
    {
        using IDisposable lease = await this.ReadLeaseAsync(id);
        string filename = ValidateFilename(upload.Filename);
        FirImpulse impulse = await this.GetAsync(id);
        DecodedImpulse decoded = await this.DecodeUploadAsync(upload, body, cancellation);
        if (decoded.Channels.Length != impulse.Channels)
            throw Invalid("variant_channels", new ErrorParameter("channels", decoded.Channels.Length), new ErrorParameter("expected", impulse.Channels));
        CheckNewVariant(impulse, decoded.SampleRateHz);
        StoredVariant stored = await this.WriteVariantAsync(id, decoded.Channels);
        await this.CommitVariantAsync(id, decoded.SampleRateHz, stored, new VariantOrigin.Uploaded(filename));
        return await this.GetAsync(id);
    }

    /// <summary>
    /// Every impulse with its variants, by name
    /// </summary>
    public async Task<List<FirImpulse>> ListAsync()
    {
        await using SqliteConnection connection = await this.OpenAsync();
        // One read transaction: the impulses and their variants are of the same moment
        await using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        List<ImpulseRow> rows = new List<ImpulseRow>();
        await using (SqliteCommand command = Command(
            connection,
            transaction,
            SelectImpulses + " ORDER BY name COLLATE NOCASE, impulse_key"))
        await using (SqliteDataReader reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                rows.Add(ImpulseRow.Read(reader));
            }
        }
        Dictionary<string, List<ChannelRole>> maps = await this.ChannelMapsAsync(connection, transaction, null);
        Dictionary<string, List<FirVariant>> variants = await VariantsByImpulseAsync(connection, transaction, null);
        return rows.Select(row => ImpulseFromRow(row, maps[row.Id], variants.GetValueOrDefault(row.Id) ?? [])).ToList();
    }

    /// <summary>
    /// The impulse <paramref name="id"/> with its variants
    /// </summary>
    /// <exception cref="EngineError">The impulse does not exist</exception>
    public async Task<FirImpulse> GetAsync(string id)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand command = Command(
            connection,
            null,
            SelectImpulses + " WHERE impulse_key = $id",
            new CommandParameter("$id", id));
        ImpulseRow row;
        await using (SqliteDataReader reader = await command.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync())
                throw EngineError.NotFound("fir_impulse");
            row = ImpulseRow.Read(reader);
        }
        Dictionary<string, List<ChannelRole>> maps = await this.ChannelMapsAsync(connection, null, id);
        return ImpulseFromRow(row, maps[id], (await VariantsByImpulseAsync(connection, null, id)).GetValueOrDefault(id) ?? []);
    }

    /// <summary>
    /// Renames an impulse or changes its channel description; an impulse used by a profile must keep fitting a
    /// stream of <paramref name="streamChannels"/> channels
    /// </summary>
    /// <exception cref="EngineError">The update is invalid, or the impulse is in use</exception>
    public async Task<FirImpulse> UpdateAsync(string id, ImpulseUpdate update, ushort streamChannels)
    {
        FirImpulse impulse = await this.GetAsync(id);
        string? name = update.Name is null ? null : ValidateName(update.Name);
        // A profile validated against the old description must not be saved after the new one: the change waits
        // for no profile to hold the impulse
        using IDisposable? exclusive = update.ChannelMap is null ? null : this.ExclusiveLease(id);
        if (update.ChannelMap is IReadOnlyList<ChannelRole> map)
        {
            ValidateChannelMap(impulse, map);
            await using SqliteConnection connection = await this.OpenAsync();
            if (await ReferenceCountAsync(connection, null, id) != 0)
            {
                try
                {
                    StreamRoutes(map, streamChannels);
                }
                catch (ArgumentException)
                {
                    throw Invalid("channel_map_used", new ErrorParameter("channels", streamChannels));
                }
            }
        }
        await using (SqliteConnection connection = await this.OpenAsync())
        await using (SqliteTransaction transaction = connection.BeginTransaction())
        {
            await using (SqliteCommand command = Command(
                connection,
                transaction,
                "UPDATE fir_impulses SET name = COALESCE($name, name) WHERE impulse_key = $id",
                new CommandParameter("$name", name),
                new CommandParameter("$id", id)))
            {
                await command.ExecuteNonQueryAsync();
            }
            if (update.ChannelMap is IReadOnlyList<ChannelRole> channelMap)
            {
                await using (SqliteCommand delete = Command(
                    connection,
                    transaction,
                    "DELETE FROM fir_impulse_channels WHERE impulse_id = (SELECT id FROM fir_impulses WHERE impulse_key = $id)",
                    new CommandParameter("$id", id)))
                {
                    await delete.ExecuteNonQueryAsync();
                }
                await this.WriteChannelMapAsync(connection, transaction, id, channelMap);
            }
            await transaction.CommitAsync();
        }
        return await this.GetAsync(id);
    }

    /// <summary>
    /// Deletes an impulse no profile uses, with its files
    /// </summary>
    /// <exception cref="EngineError">The impulse does not exist or is in use</exception>
    public async Task DeleteAsync(string id)
    {
        using IDisposable exclusive = this.ExclusiveLease(id);
        await using (SqliteConnection connection = await this.OpenAsync())
        await using (SqliteTransaction transaction = connection.BeginTransaction())
        {
            await using (SqliteCommand exists = Command(connection, transaction, "SELECT id FROM fir_impulses WHERE impulse_key = $id", new CommandParameter("$id", id)))
            {
                if (await exists.ExecuteScalarAsync() is null)
                    throw EngineError.NotFound("fir_impulse");
            }
            if (await ReferenceCountAsync(connection, transaction, id) != 0)
                throw UsedByProfile();
            await using (SqliteCommand delete = Command(connection, transaction, "DELETE FROM fir_impulses WHERE impulse_key = $id", new CommandParameter("$id", id)))
            {
                await delete.ExecuteNonQueryAsync();
            }
            await transaction.CommitAsync();
        }
        this.RemoveDirectory(id);
    }

    /// <summary>
    /// Removes one variant. An uploaded variant is protected like the impulse while a profile uses it, and the
    /// last uploaded variant cannot go.
    /// </summary>
    /// <exception cref="EngineError">The variant does not exist or cannot be removed</exception>
    public async Task DeleteVariantAsync(string id, uint sampleRateHz)
    {
        using IDisposable exclusive = this.ExclusiveLease(id);
        FirImpulse impulse = await this.GetAsync(id);
        FirVariant variant = impulse.Variants.FirstOrDefault(variant => variant.SampleRateHz == sampleRateHz)
            ?? throw EngineError.NotFound("fir_variant");
        string fileStem;
        await using (SqliteConnection connection = await this.OpenAsync())
        await using (SqliteTransaction transaction = connection.BeginTransaction())
        {
            if (variant.Origin is VariantOrigin.Uploaded)
            {
                if (await ReferenceCountAsync(connection, transaction, id) != 0)
                    throw UsedByProfile();
                if (impulse.Variants.Count(candidate => candidate.Origin is VariantOrigin.Uploaded) == 1)
                    throw EngineError.Conflict("last_uploaded_variant");
            }
            await using (SqliteCommand delete = Command(
                connection,
                transaction,
                "DELETE FROM fir_variants WHERE impulse_id = (SELECT id FROM fir_impulses WHERE impulse_key = $id) AND sample_rate_hz = $rate RETURNING file_stem",
                new CommandParameter("$id", id),
                new CommandParameter("$rate", (long)sampleRateHz)))
            {
                fileStem = (string)(await delete.ExecuteScalarAsync())!;
            }
            await transaction.CommitAsync();
        }
        this.RemoveFiles(id, fileStem, impulse.Channels);
    }

    /// <summary>
    /// Reference rates without a variant
    /// </summary>
    /// <exception cref="EngineError">The impulse does not exist</exception>
    public async Task<List<uint>> MissingRatesAsync(string id)
    {
        FirImpulse impulse = await this.GetAsync(id);
        return VariantGeneration.ReferenceRates
            .Where(rate => impulse.Variants.All(variant => variant.SampleRateHz != rate))
            .ToList();
    }

    /// <summary>
    /// Generates the requested missing reference rates, each from the closest uploaded variant
    /// </summary>
    /// <exception cref="EngineError">A rate cannot be generated</exception>
    public async Task<FirImpulse> GenerateAsync(string id, IReadOnlyList<uint> rates, CancellationToken cancellation)
    {
        using IDisposable lease = await this.ReadLeaseAsync(id);
        FirImpulse impulse = await this.GetAsync(id);
        List<uint> targets = rates.Distinct().Order().ToList();
        if (targets.Count == 0)
            throw Invalid("no_rates");
        foreach (uint rate in targets)
        {
            if (!VariantGeneration.ReferenceRates.Contains(rate))
                throw Invalid("not_reference_rate", new ErrorParameter("rate", rate));
            CheckNewVariant(impulse, rate);
        }
        // Every target adds a variant: the cap holds for all of them, before any work
        if (impulse.Variants.Count + targets.Count > MaxVariants)
            throw TooManyVariants();
        List<uint> uploaded = impulse.Variants
            .Where(variant => variant.Origin is VariantOrigin.Uploaded)
            .Select(variant => variant.SampleRateHz)
            .ToList();
        Dictionary<uint, string> stems = await this.VariantStemsAsync(id);
        Dictionary<uint, double[][]> sources = new Dictionary<uint, double[][]>();
        foreach (uint target in targets)
        {
            uint source = VariantGeneration.NearestSource(uploaded, target) ?? throw EngineError.Internal();
            if (!sources.TryGetValue(source, out double[][]? coefficients))
            {
                coefficients = await this.ReadVariantAsync(id, stems[source], impulse.Channels);
                sources[source] = coefficients;
            }
            double[][] generated;
            await this._engine.ImpulseJobs.WaitAsync(cancellation);
            try
            {
                generated = await VariantGeneration.ResampleAsync(coefficients, source, target, cancellation);
            }
            finally
            {
                this._engine.ImpulseJobs.Release();
            }
            StoredVariant stored = await this.WriteVariantAsync(id, generated);
            await this.CommitVariantAsync(id, target, stored, new VariantOrigin.Generated(source));
        }
        return await this.GetAsync(id);
    }

    /// <summary>
    /// The frequency response of each file channel of a variant on <paramref name="grid"/>, by default the grid for
    /// its rate
    /// </summary>
    /// <exception cref="EngineError">The grid is invalid, or the variant does not exist</exception>
    public async Task<VariantResponse> VariantResponseAsync(string id, uint sampleRateHz, Grid? grid, CancellationToken cancellation)
    {
        grid ??= Grid.ForPcmRate(sampleRateHz);
        if (!grid.Valid())
            throw EngineError.Unprocessable("invalid_grid");
        if (grid.MaximumHz > sampleRateHz / 2.0)
            throw EngineError.Unprocessable("invalid_grid");
        using IDisposable lease = await this.ReadLeaseAsync(id);
        FirImpulse impulse = await this.GetAsync(id);
        if (impulse.Variants.All(variant => variant.SampleRateHz != sampleRateHz))
            throw EngineError.NotFound("fir_variant");
        string stem = (await this.VariantStemsAsync(id)).GetValueOrDefault(sampleRateHz) ?? throw EngineError.Internal();
        await this._engine.AnalysisJobs.WaitAsync(cancellation);
        try
        {
            double[][] channels = await this.ReadVariantAsync(id, stem, impulse.Channels);
            return await Task.Run(() => ChannelResponses(channels, impulse.ChannelMap, sampleRateHz, grid), cancellation);
        }
        finally
        {
            this._engine.AnalysisJobs.Release();
        }
    }

    /// <summary>
    /// Leases and resolves the impulses <paramref name="ids"/>, checking that every channel file is a private
    /// regular file. The leases keep the impulses from being deleted until the resolver is disposed.
    /// </summary>
    /// <exception cref="EngineError">An impulse does not exist or its files are not private</exception>
    internal async Task<ImpulseResolver> ResolverForIdsAsync(IReadOnlyList<string> ids)
    {
        ImpulseResolver resolver = new ImpulseResolver();
        try
        {
            foreach (string id in ids)
            {
                resolver.Leases.Add(await this.ReadLeaseAsync(id));
                FirImpulse impulse = await this.GetAsync(id);
                Dictionary<uint, string> stems = await this.VariantStemsAsync(id);
                SortedDictionary<uint, ResolvedVariant> variants = new SortedDictionary<uint, ResolvedVariant>();
                foreach (FirVariant variant in impulse.Variants)
                {
                    string stem = stems.GetValueOrDefault(variant.SampleRateHz) ?? throw EngineError.Internal();
                    List<string> paths = new List<string>(impulse.Channels);
                    for (int channel = 1; channel <= impulse.Channels; channel++)
                    {
                        // The form under the data directory as configured: preparation validates it again and only
                        // then binds the canonical file
                        string path = this.Storage.ChannelPath(id, stem, channel);
                        this.Storage.ValidatePrivateRegularFile(path);
                        paths.Add(path);
                    }
                    variants[variant.SampleRateHz] = new ResolvedVariant(variant.Sha256, variant.PeakOffsetSamples, variant.Taps, paths);
                }
                resolver.Entries[id] = new ResolvedImpulse(impulse.Id, impulse.Name, impulse.ChannelMap, variants);
            }
            return resolver;
        }
        catch
        {
            resolver.Dispose();
            throw;
        }
    }

    /// <summary>
    /// An impulse that fails the library checks
    /// </summary>
    internal static EngineError Invalid(string reason, params ErrorParameter[] parameters) =>
        EngineError.Unprocessable("invalid_impulse", [new ErrorParameter("reason", reason), .. parameters]);

    #endregion

    #region Private methods

    /// <summary>
    /// The conflict of an impulse that a profile uses
    /// </summary>
    private static EngineError UsedByProfile() => EngineError.Conflict("impulse_in_use");

    /// <summary>
    /// The conflict of an impulse that already has a variant at <paramref name="sampleRateHz"/>
    /// </summary>
    private static EngineError VariantExists(uint sampleRateHz) =>
        EngineError.Conflict("variant_exists", new ErrorParameter("rate", sampleRateHz));

    /// <summary>
    /// The failure of an impulse that would hold more than <see cref="MaxVariants"/> variants
    /// </summary>
    private static EngineError TooManyVariants() => Invalid("too_many_variants", new ErrorParameter("max", MaxVariants));

    /// <summary>
    /// Checks a new channel description of <paramref name="impulse"/>: one role per file channel, every channel only
    /// for a mono file, and distinct routes between channels from 1
    /// </summary>
    /// <param name="impulse">The impulse</param>
    /// <param name="map">The new channel description</param>
    /// <exception cref="EngineError">The description is invalid</exception>
    private static void ValidateChannelMap(FirImpulse impulse, IReadOnlyList<ChannelRole> map)
    {
        if (map.Count != impulse.Channels)
            throw Invalid("channel_map_length", new ErrorParameter("expected", impulse.Channels));
        HashSet<ChannelRole.Route> routes = new HashSet<ChannelRole.Route>();
        foreach (ChannelRole role in map)
        {
            switch (role)
            {
                case ChannelRole.EveryChannel:
                    if (impulse.Channels != 1)
                        throw Invalid("every_channel_mono");
                    break;
                case ChannelRole.Route route:
                    if (route.InputChannel == 0 || route.OutputChannel == 0 || !routes.Add(route))
                        throw Invalid("routes");
                    break;
            }
        }
    }

    /// <summary>
    /// The response of each file channel on <paramref name="grid"/>, with its phase referred to the nominal centre
    /// that SoX <c>fir</c> compensates
    /// </summary>
    /// <param name="channels">The coefficients of each file channel</param>
    /// <param name="channelMap">What each file channel represents</param>
    /// <param name="sampleRateHz">The rate of the variant</param>
    /// <param name="grid">The requested frequencies</param>
    /// <returns>The response of the variant</returns>
    private static VariantResponse ChannelResponses(double[][] channels, IReadOnlyList<ChannelRole> channelMap, uint sampleRateHz, Grid grid)
    {
        int fftLength = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(channels[0].Length, ResponseAnalyzer.MinFft));
        GridSampling sampling = ResponseAnalyzer.GridBins(grid, sampleRateHz, fftLength);
        List<BinBlock> blocks = sampling.Bins.Select(bin => new BinBlock(bin, bin)).ToList();
        List<ChannelTransfer> transfers = new List<ChannelTransfer>(channels.Length);
        for (int index = 0; index < channels.Length; index++)
        {
            List<Complex> spectrum = ResponseAnalyzer.FirSpectrum(channels[index], blocks, fftLength);
            List<double?> magnitudes = new List<double?>(spectrum.Count);
            List<double> phases = new List<double>(spectrum.Count);
            foreach (Complex value in spectrum)
            {
                double magnitude = double.Hypot(value.Real, value.Imaginary);
                magnitudes.Add(magnitude > 0.0 ? 20.0 * Math.Log10(magnitude) : null);
                phases.Add(Math.Atan2(value.Imaginary, value.Real));
            }

            transfers.Add(new ChannelTransfer((ushort)(index + 1), channelMap[index], magnitudes, phases));
        }

        return new VariantResponse(sampleRateHz, sampling.Frequencies, transfers);
    }

    /// <summary>
    /// The coefficients of each file channel of the variant stored under <paramref name="fileStem"/>
    /// </summary>
    private async Task<double[][]> ReadVariantAsync(string impulseId, string fileStem, int channels)
    {
        double[][] result = new double[channels][];
        for (int channel = 1; channel <= channels; channel++)
        {
            result[channel - 1] = await this.Storage.ReadCoefficientsAsync(
                this.Storage.ValidatePrivateRegularFile(this.Storage.ChannelPath(impulseId, fileStem, channel)));
        }
        return result;
    }

    /// <summary>
    /// Decodes an upload and checks its size, sample rate and coefficients
    /// </summary>
    /// <exception cref="EngineError">The upload is invalid</exception>
    private async Task<DecodedImpulse> DecodeUploadAsync(Upload upload, byte[] body, CancellationToken cancellation)
    {
        if (body.Length == 0 || body.Length > MaxUploadBytes)
            throw Invalid("file_size", new ErrorParameter("max", MaxUploadBytes));
        DecodedImpulse decoded = await ImpulseDecoder.DecodeAsync(this._engine, this.Storage, upload.Format, upload.SampleRateHz, body, cancellation);
        if (!ProfileDocument.ValidPcmRate(decoded.SampleRateHz))
            throw Invalid("sample_rate", new ErrorParameter("min", 8000), new ErrorParameter("max", 768000));
        ValidateCoefficients(decoded.Channels, MaxUploadTaps);
        return decoded;
    }

    /// <summary>
    /// Checks that the channels hold 1 to <paramref name="maxTaps"/> finite coefficients each, all of the same length
    /// </summary>
    /// <exception cref="EngineError">The coefficients are invalid</exception>
    private static void ValidateCoefficients(double[][] channels, int maxTaps)
    {
        if (channels.Length == 0
            || channels[0].Length == 0
            || channels[0].Length > maxTaps
            || channels.Any(channel => channel.Length != channels[0].Length))
        {
            throw Invalid("taps", new ErrorParameter("max", maxTaps));
        }
        if (channels.Any(channel => channel.Any(value => !double.IsFinite(value) || Math.Abs(value) > MaxCoefficientAbs)))
            throw Invalid("coefficients", new ErrorParameter("max", MaxCoefficientAbs));
    }

    /// <summary>
    /// Checks that <paramref name="impulse"/> has no variant at <paramref name="sampleRateHz"/> and room for one
    /// </summary>
    /// <exception cref="EngineError">The variant exists or the impulse is full</exception>
    private static void CheckNewVariant(FirImpulse impulse, uint sampleRateHz)
    {
        if (impulse.Variants.Any(variant => variant.SampleRateHz == sampleRateHz))
            throw VariantExists(sampleRateHz);
        if (impulse.Variants.Count >= MaxVariants)
            throw TooManyVariants();
    }

    /// <summary>
    /// Writes the canonical coefficient files of a new variant
    /// </summary>
    private async Task<StoredVariant> WriteVariantAsync(string impulseId, double[][] channels)
    {
        ValidateCoefficients(channels, MaxVariantTaps);
        this.Storage.EnsurePrivateDirectory(this.Storage.ImpulseDirectory(impulseId));
        string fileStem = Guid.NewGuid().ToString();
        StringBuilder identity = new StringBuilder();
        for (int index = 0; index < channels.Length; index++)
        {
            byte[] text = Encoding.ASCII.GetBytes(ImpulseStorage.CanonicalText(channels[index]));
            try
            {
                await this.Storage.WriteNewPrivateAsync(this.Storage.ChannelPath(impulseId, fileStem, index + 1), text);
            }
            catch
            {
                this.RemoveFiles(impulseId, fileStem, index);
                throw;
            }
            identity.Append(Support.Sha256Hex(text));
        }
        // The main peak, across all channels, is measured from the nominal centre len-1-(len>>1) that the SoX `fir`
        // effect compensates. On equal magnitudes the earliest tap is the peak.
        int length = channels[0].Length;
        int center = length - 1 - (length >> 1);
        int peak = 0;
        double magnitude = -1.0;
        for (int index = 0; index < length; index++)
        {
            foreach (double[] channel in channels)
            {
                double value = Math.Abs(channel[index]);
                if (value > magnitude)
                {
                    magnitude = value;
                    peak = index;
                }
            }
        }
        return new StoredVariant(
            fileStem,
            channels.Length,
            channels[0].Length,
            Support.Sha256Hex(Encoding.ASCII.GetBytes(identity.ToString())),
            (long)peak - center);
    }

    /// <summary>
    /// Records the stored variant in the catalog; its files go when the record fails
    /// </summary>
    private async Task CommitVariantAsync(string impulseId, uint sampleRateHz, StoredVariant stored, VariantOrigin origin)
    {
        try
        {
            await using SqliteConnection connection = await this.OpenAsync();
            await using SqliteTransaction transaction = connection.BeginTransaction();
            await InsertVariantAsync(connection, transaction, impulseId, sampleRateHz, stored, origin);
            await transaction.CommitAsync();
        }
        catch
        {
            this.RemoveFiles(impulseId, stored.FileStem, stored.Channels);
            throw;
        }
    }

    /// <summary>
    /// Inserts the catalog row of a stored variant
    /// </summary>
    /// <exception cref="EngineError">The variant exists, or the impulse does not</exception>
    private static async Task InsertVariantAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string impulseId,
        uint sampleRateHz,
        StoredVariant stored,
        VariantOrigin origin)
    {
        await using SqliteCommand command = Command(
            connection,
            transaction,
            "INSERT INTO fir_variants (impulse_id, sample_rate_hz, file_stem, taps, sha256, filename, generated_from_hz, peak_offset_samples, peak_offset_seconds) SELECT id, $rate, $stem, $taps, $sha256, $filename, $generated, $offset, $seconds FROM fir_impulses WHERE impulse_key = $impulse",
            new CommandParameter("$impulse", impulseId),
            new CommandParameter("$rate", (long)sampleRateHz),
            new CommandParameter("$stem", stored.FileStem),
            new CommandParameter("$taps", (long)stored.Taps),
            new CommandParameter("$sha256", stored.Sha256),
            new CommandParameter("$filename", (origin as VariantOrigin.Uploaded)?.Filename),
            new CommandParameter("$generated", (origin as VariantOrigin.Generated)?.FromSampleRateHz is uint generatedFrom ? (long)generatedFrom : null),
            new CommandParameter("$offset", stored.PeakOffset),
            new CommandParameter("$seconds", (double)stored.PeakOffset / sampleRateHz));
        int inserted;
        try
        {
            inserted = await command.ExecuteNonQueryAsync();
        }
        catch (SqliteException error)
        {
            // A unique violation means the variant exists
            if (error.SqliteExtendedErrorCode == 2067)
                throw VariantExists(sampleRateHz);
            throw;
        }
        // Without the row of the impulse nothing is inserted: the impulse is gone
        if (inserted == 0)
            throw EngineError.NotFound("fir_impulse");
    }

    /// <summary>
    /// The variants of the impulse <paramref name="id"/>, or of every impulse when it is <see langword="null"/>, by impulse id
    /// </summary>
    private static async Task<Dictionary<string, List<FirVariant>>> VariantsByImpulseAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string? id)
    {
        await using SqliteCommand command = Command(
            connection,
            transaction,
            "SELECT i.impulse_key, v.sample_rate_hz, v.taps, v.sha256, v.filename, v.generated_from_hz, v.peak_offset_samples, v.peak_offset_seconds, v.created_at FROM fir_variants AS v JOIN fir_impulses AS i ON i.id = v.impulse_id WHERE $id IS NULL OR i.impulse_key = $id ORDER BY v.sample_rate_hz",
            new CommandParameter("$id", id));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        Dictionary<string, List<FirVariant>> result = new Dictionary<string, List<FirVariant>>(StringComparer.Ordinal);
        while (await reader.ReadAsync())
        {
            // A variant has either the name of its upload or the rate it was generated from
            VariantOrigin origin;
            if (!reader.IsDBNull(4) && reader.IsDBNull(5))
            {
                origin = new VariantOrigin.Uploaded(reader.GetString(4));
            }
            else if (reader.IsDBNull(4) && !reader.IsDBNull(5))
            {
                origin = new VariantOrigin.Generated(checked((uint)reader.GetInt64(5)));
            }
            else
            {
                throw EngineError.Internal();
            }
            string impulseId = reader.GetString(0);
            if (!result.TryGetValue(impulseId, out List<FirVariant>? variants))
            {
                variants = [];
                result[impulseId] = variants;
            }
            variants.Add(new FirVariant(
                checked((uint)reader.GetInt64(1)),
                checked((uint)reader.GetInt64(2)),
                reader.GetString(3),
                origin,
                reader.GetInt64(6),
                reader.GetDouble(7),
                DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(8))));
        }
        return result;
    }

    /// <summary>
    /// The file stem of each variant of the impulse, by sample rate
    /// </summary>
    private async Task<Dictionary<uint, string>> VariantStemsAsync(string id)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand command = Command(
            connection,
            null,
            "SELECT sample_rate_hz, file_stem FROM fir_variants WHERE impulse_id = (SELECT id FROM fir_impulses WHERE impulse_key = $id)",
            new CommandParameter("$id", id));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        Dictionary<uint, string> stems = new Dictionary<uint, string>();
        while (await reader.ReadAsync())
        {
            stems[checked((uint)reader.GetInt64(0))] = reader.GetString(1);
        }
        return stems;
    }

    /// <summary>
    /// The impulse of a catalog row, with its channel description and its variants
    /// </summary>
    private static FirImpulse ImpulseFromRow(ImpulseRow row, List<ChannelRole> map, List<FirVariant> variants) =>
        new FirImpulse(row.Id, row.Name, checked((ushort)row.Channels), map, DateTimeOffset.FromUnixTimeSeconds(row.CreatedAt), variants);

    /// <summary>
    /// The channel description of the impulse <paramref name="id"/>, or of every impulse when it is
    /// <see langword="null"/>, by impulse id, in the order of the file channels
    /// </summary>
    private async Task<Dictionary<string, List<ChannelRole>>> ChannelMapsAsync(SqliteConnection connection, SqliteTransaction? transaction, string? id)
    {
        await using SqliteCommand command = Command(
            connection,
            transaction,
            @"SELECT i.impulse_key, c.channel_role_id, c.input_channel, c.output_channel
            FROM fir_impulse_channels AS c JOIN fir_impulses AS i ON i.id = c.impulse_id
            WHERE $id IS NULL OR i.impulse_key = $id
            ORDER BY c.impulse_id, c.file_channel",
            new CommandParameter("$id", id));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        Dictionary<string, List<ChannelRole>> result = new Dictionary<string, List<ChannelRole>>(StringComparer.Ordinal);
        while (await reader.ReadAsync())
        {
            ChannelRole role = this.Domains.Name(EngineSchema.ChannelRoles, reader.GetInt64(1)) switch
            {
                EngineSchema.RoleEveryChannel => new ChannelRole.EveryChannel(),
                EngineSchema.RoleRoute => new ChannelRole.Route(checked((ushort)reader.GetInt64(2)), checked((ushort)reader.GetInt64(3))),
                string other => throw new InvalidOperationException($"channel role {other} has no record"),
            };
            string impulseId = reader.GetString(0);
            if (!result.TryGetValue(impulseId, out List<ChannelRole>? map))
            {
                map = [];
                result[impulseId] = map;
            }
            map.Add(role);
        }
        return result;
    }

    /// <summary>
    /// Writes <paramref name="map"/> as the rows of the file channels of the impulse <paramref name="id"/>, which has none
    /// </summary>
    private async Task WriteChannelMapAsync(SqliteConnection connection, SqliteTransaction transaction, string id, IReadOnlyList<ChannelRole> map)
    {
        for (int index = 0; index < map.Count; index++)
        {
            (string role, ushort? input, ushort? output) = map[index] switch
            {
                ChannelRole.EveryChannel => (EngineSchema.RoleEveryChannel, (ushort?)null, (ushort?)null),
                ChannelRole.Route route => (EngineSchema.RoleRoute, route.InputChannel, route.OutputChannel),
                _ => throw new InvalidOperationException("unknown channel role"),
            };
            await using SqliteCommand insert = Command(
                connection,
                transaction,
                @"INSERT INTO fir_impulse_channels (impulse_id, file_channel, channel_role_id, input_channel, output_channel)
                SELECT id, $channel, $role, $input, $output FROM fir_impulses WHERE impulse_key = $id",
                new CommandParameter("$id", id),
                new CommandParameter("$channel", index + 1),
                new CommandParameter("$role", this.Domains.Id(EngineSchema.ChannelRoles, role)),
                new CommandParameter("$input", input),
                new CommandParameter("$output", output));
            await insert.ExecuteNonQueryAsync();
        }
    }

    /// <summary>
    /// The number of profiles that refer to the impulse
    /// </summary>
    private static async Task<long> ReferenceCountAsync(SqliteConnection connection, SqliteTransaction? transaction, string id)
    {
        await using SqliteCommand command = Command(
            connection,
            transaction,
            @"SELECT COUNT(DISTINCT e.profile_id) FROM profile_fir_elements AS f JOIN profile_elements AS e ON e.id = f.element_id
            WHERE f.impulse_id = (SELECT id FROM fir_impulses WHERE impulse_key = $id)",
            new CommandParameter("$id", id));
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// Deletes the first <paramref name="channels"/> channel files of a variant; a file that is missing or not private stays
    /// </summary>
    private void RemoveFiles(string impulseId, string fileStem, int channels)
    {
        for (int channel = 1; channel <= channels; channel++)
        {
            string path;
            try
            {
                path = this.Storage.ValidatePrivateRegularFile(this.Storage.ChannelPath(impulseId, fileStem, channel));
            }
            catch (EngineError)
            {
                continue;
            }
            try
            {
                File.Delete(path);
            }
            catch (Exception error)
            {
                if (error is not IOException && error is not UnauthorizedAccessException)
                    throw;
                this._logger.LogWarning("could not remove an impulse coefficient file impulse_id={ImpulseId} error={Error}", impulseId, error.Message);
            }
        }
    }

    /// <summary>
    /// Deletes the directory of an impulse when it is private
    /// </summary>
    private void RemoveDirectory(string impulseId)
    {
        string directory = this.Storage.ImpulseDirectory(impulseId);
        if (!Path.Exists(directory) && new FileInfo(directory).LinkTarget is null)
            return;
        string canonical;
        try
        {
            canonical = this.Storage.EnsurePrivateDirectory(directory);
        }
        catch (EngineError)
        {
            this._logger.LogWarning("impulse directory is not private; left in place impulse_id={ImpulseId}", impulseId);
            return;
        }
        try
        {
            Directory.Delete(canonical, recursive: true);
        }
        catch (Exception error)
        {
            if (error is not IOException && error is not UnauthorizedAccessException)
                throw;
            this._logger.LogWarning("could not remove the impulse directory impulse_id={ImpulseId} error={Error}", impulseId, error.Message);
        }
    }

    /// <summary>
    /// A shared lease of the impulse, as readers take it: it waits while a deletion or a channel-description
    /// change holds the impulse
    /// </summary>
    private async Task<IDisposable> ReadLeaseAsync(string id)
    {
        while (true)
        {
            Task wait;
            lock (this._locks)
            {
                ImpulseLock entry = this.LockEntry(id);
                if (!entry.Writing)
                {
                    entry.Readers++;
                    return new Lease(() => this.Leave(id, entry, reader: true));
                }
                entry.WriterDone ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                wait = entry.WriterDone.Task;
            }
            await wait;
        }
    }

    /// <summary>
    /// The impulse taken exclusively, as deletions and channel-description changes need it
    /// </summary>
    /// <exception cref="EngineError">Someone holds the impulse</exception>
    private IDisposable ExclusiveLease(string id)
    {
        lock (this._locks)
        {
            ImpulseLock entry = this.LockEntry(id);
            if (entry.Writing || entry.Readers > 0)
                throw EngineError.Conflict("impulse_busy");
            entry.Writing = true;
            return new Lease(() => this.Leave(id, entry, reader: false));
        }
    }

    /// <summary>
    /// The lock state of <paramref name="id"/>, created when missing; the caller holds <see cref="_locks"/>
    /// </summary>
    private ImpulseLock LockEntry(string id)
    {
        if (!this._locks.TryGetValue(id, out ImpulseLock? entry))
        {
            entry = new ImpulseLock();
            this._locks[id] = entry;
        }
        return entry;
    }

    /// <summary>
    /// Ends a lease; the state of an impulse nobody holds is dropped
    /// </summary>
    private void Leave(string id, ImpulseLock entry, bool reader)
    {
        lock (this._locks)
        {
            if (reader)
            {
                entry.Readers--;
            }
            else
            {
                entry.Writing = false;
                entry.WriterDone?.SetResult();
                entry.WriterDone = null;
            }
            if (entry.Readers == 0 && !entry.Writing)
                this._locks.Remove(id);
        }
    }

    /// <summary>
    /// The trimmed impulse name, when it has 1 to <see cref="MaxNameCharacters"/> characters
    /// </summary>
    /// <exception cref="EngineError">The name is invalid</exception>
    private static string ValidateName(string name)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0 || trimmed.EnumerateRunes().Count() > MaxNameCharacters)
            throw Invalid("name_length", new ErrorParameter("max", MaxNameCharacters));
        return trimmed;
    }

    /// <summary>
    /// The trimmed upload name, when it is 1 to <see cref="MaxFilenameCharacters"/> printable characters and no path
    /// </summary>
    /// <exception cref="EngineError">The filename is invalid</exception>
    private static string ValidateFilename(string filename)
    {
        filename = filename.Trim();
        if (filename.Length == 0
            || filename.EnumerateRunes().Count() > MaxFilenameCharacters
            || filename.Any(char.IsControl)
            || filename.IndexOfAny(['/', '\\']) >= 0
            || filename == "."
            || filename == "..")
        {
            throw Invalid("filename", new ErrorParameter("max", MaxFilenameCharacters));
        }
        return filename;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The private files of the library
    /// </summary>
    internal ImpulseStorage Storage { get; }

    /// <summary>
    /// The engine the library decodes with, and whose jobs the analyses share
    /// </summary>
    internal SoxEngine Engine => this._engine;

    #endregion

    #region Nested classes

    /// <summary>
    /// The coefficient files of a variant written to disk
    /// </summary>
    /// <param name="FileStem">The common start of the file names</param>
    /// <param name="Channels">The channel files</param>
    /// <param name="Taps">Taps per channel</param>
    /// <param name="Sha256">Identity of the coefficient files</param>
    /// <param name="PeakOffset">Distance of the main peak from the centre <c>fir</c> compensates</param>
    private sealed record StoredVariant(string FileStem, int Channels, int Taps, string Sha256, long PeakOffset);

    /// <summary>
    /// The row of an impulse in the catalog
    /// </summary>
    /// <param name="Id">The id</param>
    /// <param name="Name">The name</param>
    /// <param name="Channels">The channels of its files</param>
    /// <param name="CreatedAt">The creation, in Unix seconds</param>
    private sealed record ImpulseRow(string Id, string Name, long Channels, long CreatedAt)
    {
        /// <summary>
        /// The row the reader is positioned on, with the columns of <see cref="SelectImpulses"/>
        /// </summary>
        public static ImpulseRow Read(SqliteDataReader reader) =>
            new ImpulseRow(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3));
    }

    /// <summary>
    /// The leases of one impulse: readers share it and wait for a writer; a writer only tries, and fails while
    /// anyone holds it
    /// </summary>
    private sealed class ImpulseLock
    {
        /// <summary>
        /// Holders of the shared lease
        /// </summary>
        public int Readers { get; set; }

        /// <summary>
        /// A writer holds the impulse
        /// </summary>
        public bool Writing { get; set; }

        /// <summary>
        /// Completes when the writer leaves, for the readers that wait
        /// </summary>
        public TaskCompletionSource? WriterDone { get; set; }
    }

    /// <summary>
    /// A lease that ends once, when disposed
    /// </summary>
    private sealed class Lease : IDisposable
    {
        /// <summary>
        /// Called once, when the lease ends
        /// </summary>
        private readonly Action _release;

        /// <summary>
        /// Set once the lease has ended
        /// </summary>
        private int _done;

        /// <summary>
        /// Creates a lease that calls <paramref name="release"/> when it ends
        /// </summary>
        public Lease(Action release) => this._release = release;

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref this._done, 1) == 0)
                this._release();
        }
    }

    #endregion
}

/// <summary>
/// What one channel of the impulse files represents
/// </summary>
public abstract record ChannelRole
{
    /// <summary>
    /// The only channel of the file, applied to each stream channel on its own
    /// </summary>
    public sealed record EveryChannel : ChannelRole;

    /// <summary>
    /// The path from one stream input channel to one output channel
    /// </summary>
    /// <param name="InputChannel">The stream input, from 1</param>
    /// <param name="OutputChannel">The stream output, from 1</param>
    public sealed record Route(ushort InputChannel, ushort OutputChannel) : ChannelRole;
}

/// <summary>
/// One stream path of an impulse, with the file channel that filters it
/// </summary>
/// <param name="InputChannel">The stream input, from 1</param>
/// <param name="OutputChannel">The stream output, from 1</param>
/// <param name="FileChannel">The channel of the impulse files, from 1</param>
public sealed record StreamRoute(ushort InputChannel, ushort OutputChannel, ushort FileChannel);

/// <summary>
/// An impulse of the library as the API returns it
/// </summary>
/// <param name="Id">The id</param>
/// <param name="Name">The name the user gave it</param>
/// <param name="Channels">The channels of its files</param>
/// <param name="ChannelMap">What each file channel represents</param>
/// <param name="CreatedAt">The creation, in UTC</param>
/// <param name="Variants">The variants, by rate</param>
public sealed record FirImpulse(
    string Id,
    string Name,
    ushort Channels,
    IReadOnlyList<ChannelRole> ChannelMap,
    DateTimeOffset CreatedAt,
    IReadOnlyList<FirVariant> Variants);

/// <summary>
/// The coefficients of an impulse at one sample rate
/// </summary>
/// <param name="SampleRateHz">The rate of the variant</param>
/// <param name="Taps">Taps per channel</param>
/// <param name="Sha256">Identity of the coefficient files</param>
/// <param name="Origin">Uploaded or generated</param>
/// <param name="PeakOffsetSamples">Distance of the main peak from the centre <c>fir</c> compensates</param>
/// <param name="PeakOffsetSeconds">The same distance in seconds</param>
/// <param name="CreatedAt">The creation, in UTC</param>
public sealed record FirVariant(
    uint SampleRateHz,
    uint Taps,
    string Sha256,
    VariantOrigin Origin,
    long PeakOffsetSamples,
    double PeakOffsetSeconds,
    DateTimeOffset CreatedAt);

/// <summary>
/// Whether a variant was uploaded or resampled from another variant
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Uploaded), "uploaded")]
[JsonDerivedType(typeof(Generated), "generated")]
public abstract record VariantOrigin
{
    /// <summary>
    /// An uploaded file
    /// </summary>
    /// <param name="Filename">The name of the uploaded file</param>
    public sealed record Uploaded(string Filename) : VariantOrigin;

    /// <summary>
    /// Resampled from the uploaded variant at <paramref name="FromSampleRateHz"/>
    /// </summary>
    /// <param name="FromSampleRateHz">The rate of the source variant</param>
    public sealed record Generated(uint FromSampleRateHz) : VariantOrigin;
}

/// <summary>
/// An uploaded impulse file and how to read it
/// </summary>
/// <param name="Filename">The name of the file</param>
/// <param name="Format">How to read it</param>
/// <param name="SampleRateHz">Rate of a text file; formats with a header carry their own</param>
public sealed record Upload(string Filename, UploadFormat Format, uint? SampleRateHz);

/// <summary>
/// Fields of an impulse an update may change
/// </summary>
public sealed record ImpulseUpdate
{
    /// <summary>
    /// The new name
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// The new channel description
    /// </summary>
    /// <exception cref="JsonException">The description holds a <c>null</c> role</exception>
    public IReadOnlyList<ChannelRole>? ChannelMap
    {
        get;
        init => field = value?.Contains(null!) == true
            ? throw new JsonException("invalid type: null, expected a channel role")
            : value;
    }
}

/// <summary>
/// Frequency response of each file channel of a variant
/// </summary>
/// <param name="SampleRateHz">The rate of the variant</param>
/// <param name="FrequencyHz">The analysed frequencies</param>
/// <param name="Transfers">One per file channel</param>
public sealed record VariantResponse(uint SampleRateHz, IReadOnlyList<double> FrequencyHz, IReadOnlyList<ChannelTransfer> Transfers);

/// <summary>
/// Response of one file channel, with its phase referred to the nominal centre that SoX <c>fir</c> compensates
/// </summary>
/// <param name="FileChannel">The channel, from 1</param>
/// <param name="Role">What it represents</param>
/// <param name="MagnitudeDb">The magnitude; <see langword="null"/> where it is zero</param>
/// <param name="PhaseRad">The phase</param>
public sealed record ChannelTransfer(ushort FileChannel, ChannelRole Role, IReadOnlyList<double?> MagnitudeDb, IReadOnlyList<double> PhaseRad);

/// <summary>
/// A variant with the paths of its channel files, ready to compile
/// </summary>
/// <param name="Sha256">Identity of the coefficient files</param>
/// <param name="PeakOffsetSamples">Distance of the main peak from the centre <c>fir</c> compensates</param>
/// <param name="Taps">Taps per channel</param>
/// <param name="Paths">The file of each channel</param>
internal sealed record ResolvedVariant(string Sha256, long PeakOffsetSamples, uint Taps, IReadOnlyList<string> Paths);

/// <summary>
/// An impulse with its variants by rate, ready to compile
/// </summary>
/// <param name="Id">The id</param>
/// <param name="Name">The name the user gave it</param>
/// <param name="ChannelMap">What each file channel represents</param>
/// <param name="Variants">The variants, by rate</param>
internal sealed record ResolvedImpulse(string Id, string Name, IReadOnlyList<ChannelRole> ChannelMap, SortedDictionary<uint, ResolvedVariant> Variants);

/// <summary>
/// Impulses a profile refers to, with leases that keep them from being deleted while in use
/// </summary>
internal sealed class ImpulseResolver : IDisposable
{
    /// <summary>
    /// The leases the resolver holds
    /// </summary>
    public List<IDisposable> Leases { get; } = [];

    /// <summary>
    /// The resolved impulses, by id
    /// </summary>
    public Dictionary<string, ResolvedImpulse> Entries { get; } = new Dictionary<string, ResolvedImpulse>(StringComparer.Ordinal);

    /// <summary>
    /// The resolved impulse <paramref name="id"/>
    /// </summary>
    /// <exception cref="EngineError">The impulse is not resolved: <c>not_found</c>, as when the library looks it up</exception>
    public ResolvedImpulse Resolve(string id) =>
        this.Entries.GetValueOrDefault(id) ?? throw EngineError.NotFound("fir_impulse");

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (IDisposable lease in this.Leases)
            lease.Dispose();
        this.Leases.Clear();
    }
}
