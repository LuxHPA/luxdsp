using Microsoft.Data.Sqlite;
using LuxDsp.Engine;
using LuxDsp.Engine.Playback;
using LuxDsp.Sources;
using LuxHPA.Common.Database;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace LuxDsp.Server.Settings;

/// <summary>
/// The stored runtime settings, read once at startup and replaced at every update
/// </summary>
public sealed class SettingsStore
{
    #region Constants

    /// <summary>
    /// Fewest streams that may play at the same time
    /// </summary>
    private const ulong MinPipelines = 1;

    /// <summary>
    /// Most streams that may play at the same time
    /// </summary>
    private const ulong MaxPipelines = 64;

    /// <summary>
    /// Streams that may play at the same time until another limit is stored
    /// </summary>
    private const ulong DefaultMaxPipelines = 4;

    /// <summary>
    /// Fewest samples per processing call the SoX fork accepts with <c>--buffer</c>
    /// </summary>
    private const uint MinBufferSamples = 32;

    /// <summary>
    /// Most samples per processing call the SoX fork accepts with <c>--buffer</c>
    /// </summary>
    private const uint MaxBufferSamples = 1 << 30;


    #endregion

    #region Fields

    /// <summary>
    /// The database that holds the settings
    /// </summary>
    private readonly SqliteDatabase _database;

    /// <summary>
    /// The providers of the registered sources, by kind
    /// </summary>
    private readonly Dictionary<string, ISourceProvider> _providers;

    /// <summary>
    /// The JSON of the stored settings, with the settings of the registered sources
    /// </summary>
    private readonly JsonTypeInfo<RuntimeSettings> _json;

    /// <summary>
    /// Held while an update is checked and stored
    /// </summary>
    private readonly SemaphoreSlim _updateGate = new SemaphoreSlim(1, 1);

    /// <summary>
    /// The settings in force
    /// </summary>
    private volatile RuntimeSettings _current;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the store of <paramref name="current"/>
    /// </summary>
    /// <param name="database">The database that holds the settings</param>
    /// <param name="providers">The providers of the registered sources, by kind</param>
    /// <param name="json">The JSON of the stored settings</param>
    /// <param name="current">The settings in force</param>
    private SettingsStore(SqliteDatabase database, Dictionary<string, ISourceProvider> providers, JsonTypeInfo<RuntimeSettings> json, RuntimeSettings current)
    {
        this._database = database;
        this._providers = providers;
        this._json = json;
        this._current = current;
        this.Playback = new Watch<PlaybackSettings>(PlaybackOf(current));
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Loads the stored settings; on the first start it stores the defaults, without a source
    /// </summary>
    /// <param name="database">The database that holds the settings</param>
    /// <param name="providers">The providers of the registered sources</param>
    /// <returns>The store</returns>
    /// <exception cref="InvalidOperationException">The stored settings are not valid</exception>
    public static async Task<SettingsStore> LoadAsync(SqliteDatabase database, IReadOnlyList<ISourceProvider> providers)
    {
        Dictionary<string, ISourceProvider> registered = providers.ToDictionary(provider => provider.Kind);
        JsonTypeInfo<RuntimeSettings> json = SettingsJson.For(providers);

        await using SqliteConnection connection = await database.OpenAsync();
        await using SqliteCommand select = connection.CreateCommand();
        select.CommandText = "SELECT revision,payload_json FROM runtime_settings WHERE id=1";
        RuntimeSettings? value = null;
        await using (SqliteDataReader reader = await select.ExecuteReaderAsync())
        {
            if (await reader.ReadAsync())
            {
                try
                {
                    value = JsonSerializer.Deserialize(reader.GetString(1), json)! with
                    {
                        Revision = reader.GetInt64(0),
                    };
                }
                catch (JsonException error)
                {
                    throw new InvalidOperationException($"stored runtime settings are not valid: {error.Message}", error);
                }
            }
        }
        if (value is null)
        {
            value = new RuntimeSettings(
                1,
                null,
                DefaultMaxPipelines,
                new EngineSettings { MultiThreaded = false, Backend = new CpuBackend() });
            await using SqliteCommand insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO runtime_settings VALUES(1,1,$payload)";
            insert.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(value, json));
            await insert.ExecuteNonQueryAsync();
        }

        string? problem = Problem(value, registered);
        if (problem is not null)
            throw new InvalidOperationException(problem);
        return new SettingsStore(database, registered, json, value);
    }

    /// <summary>
    /// Stores the settings <paramref name="change"/> gives from those in force, if they carry the current revision, and
    /// returns them with the revision incremented
    /// </summary>
    /// <param name="change">
    /// The settings to store from those in force, with the revision they were edited from; it throws
    /// <see cref="SettingsUpdateException"/> when the edit is not valid
    /// </param>
    /// <returns>The settings stored</returns>
    /// <exception cref="SettingsUpdateException">The update is not valid, or its revision is stale</exception>
    public async Task<RuntimeSettings> UpdateAsync(Func<RuntimeSettings, RuntimeSettings> change)
    {
        await this._updateGate.WaitAsync();
        try
        {
            RuntimeSettings value = change(this._current);
            string? problem = Problem(value, this._providers);
            if (problem is not null)
                throw new SettingsUpdateException(problem, false);
            long expected = value.Revision;
            if (expected == long.MaxValue)
                throw new SettingsUpdateException("revision exhausted", false);
            value = value with { Revision = expected + 1 };

            await using SqliteConnection connection = await this._database.OpenAsync();
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE runtime_settings SET revision=$revision,payload_json=$payload WHERE id=1 AND revision=$expected";
            command.Parameters.AddWithValue("$revision", value.Revision);
            command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(value, this._json));
            command.Parameters.AddWithValue("$expected", expected);
            if (await command.ExecuteNonQueryAsync() != 1)
                throw new SettingsUpdateException("runtime settings revision is stale", true);
            this._current = value;
            this.Playback.Publish(PlaybackOf(value));
            return value;
        }
        finally
        {
            this._updateGate.Release();
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// What the playback takes of <paramref name="settings"/>
    /// </summary>
    /// <param name="settings">The runtime settings</param>
    /// <returns>The settings of the playback</returns>
    private static PlaybackSettings PlaybackOf(RuntimeSettings settings) => new PlaybackSettings(settings.Revision, settings.MaxPipelines, settings.Engine);

    /// <summary>
    /// Why <paramref name="settings"/> are not valid, or <see langword="null"/> when they are
    /// </summary>
    /// <param name="settings">The runtime settings to check</param>
    /// <param name="providers">The providers of the registered sources, by kind</param>
    /// <returns>The problem, or <see langword="null"/></returns>
    private static string? Problem(RuntimeSettings settings, Dictionary<string, ISourceProvider> providers)
    {
        if (settings.MaxPipelines < MinPipelines || settings.MaxPipelines > MaxPipelines)
            return $"max_pipelines must be {MinPipelines}..{MaxPipelines}";
        if (settings.Source is SourceSettings source)
        {
            if (!providers.TryGetValue(source.Kind, out ISourceProvider? provider))
                return $"source {source.Kind} is not registered";

            string? sourceProblem = provider.Problem(source);
            if (sourceProblem is not null)
                return sourceProblem;
        }
        if (settings.Engine.BufferSamples < MinBufferSamples || settings.Engine.BufferSamples > MaxBufferSamples)
            return $"buffer_samples must be {MinBufferSamples}..{MaxBufferSamples}";
        return null;
    }

    #endregion

    #region Properties

    /// <summary>
    /// The settings in force
    /// </summary>
    public RuntimeSettings Current => this._current;

    /// <summary>
    /// The settings the playback follows, published on load and on every stored update
    /// </summary>
    public Watch<PlaybackSettings> Playback { get; }

    #endregion
}
