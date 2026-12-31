// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Engine;
using LuxDsp.Engine.Playback;
using LuxDsp.Server.Data;
using LuxDsp.Sources;
using LuxDsp.Transports.Raat;
using LuxDsp.Transports.SlimProto;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;

namespace LuxDsp.Server.Settings;

/// <summary>
/// The stored runtime settings, in the columns of <c>runtime_settings</c> and in the table of the kind of the source,
/// read once at startup and replaced at every update
/// </summary>
public sealed class SettingsStore : SqliteStore
{
    #region Constants

    /// <summary>
    /// Streams that may play at the same time until another limit is stored
    /// </summary>
    public const ulong DefaultMaxPipelines = 4;

    /// <summary>
    /// Fewest streams that may play at the same time
    /// </summary>
    private const ulong MinPipelines = 1;

    /// <summary>
    /// Most streams that may play at the same time
    /// </summary>
    private const ulong MaxPipelines = 64;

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
    /// The providers of the registered sources, by kind
    /// </summary>
    private readonly Dictionary<string, ISourceProvider> _providers;

    /// <summary>
    /// The tables of the kinds of source, by kind
    /// </summary>
    private readonly Dictionary<string, SourceSettingsRecords> _records;

    /// <summary>
    /// The id of the row of <c>runtime_settings</c>
    /// </summary>
    private readonly long _settingsId;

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
    /// <param name="records">The tables of the kinds of source, by kind</param>
    /// <param name="settingsId">The id of the row of <c>runtime_settings</c></param>
    /// <param name="current">The settings in force</param>
    private SettingsStore(
        SqliteDatabase database,
        Dictionary<string, ISourceProvider> providers,
        Dictionary<string, SourceSettingsRecords> records,
        long settingsId,
        RuntimeSettings current)
        : base(database)
    {
        this._providers = providers;
        this._records = records;
        this._settingsId = settingsId;
        this._current = current;
        this.Playback = new Watch<PlaybackSettings>(PlaybackOf(current));
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Loads the stored settings from the row of the instance
    /// </summary>
    /// <param name="database">The database that holds the settings</param>
    /// <param name="providers">The providers of the registered sources</param>
    /// <param name="records">The tables of the kinds of source</param>
    /// <returns>The store</returns>
    /// <exception cref="InvalidOperationException">The stored settings are not valid</exception>
    public static async Task<SettingsStore> LoadAsync(SqliteDatabase database, IReadOnlyList<ISourceProvider> providers, IReadOnlyList<SourceSettingsRecords> records)
    {
        Dictionary<string, ISourceProvider> registered = providers.ToDictionary(provider => provider.Kind);
        Dictionary<string, SourceSettingsRecords> tables = records.ToDictionary(table => table.Kind);
        DomainValues domains = database.Domains;

        await using SqliteConnection connection = await database.OpenAsync();
        await using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        long settingsId;
        RuntimeSettings value;
        await using (SqliteCommand select = Command(
            connection,
            transaction,
            @"SELECT id, revision, max_pipelines, multi_threaded, buffer_samples, engine_backend_id, vulkan_profile_id,
                source_kind_id, transport_kind_id, slimproto_port, proposed_source_kind_id, proposed_source_address
            FROM runtime_settings"))
        await using (SqliteDataReader reader = await select.ExecuteReaderAsync())
        {
            await reader.ReadAsync();
            settingsId = reader.GetInt64(0);
            Backend backend = domains.Name(ServerSchema.EngineBackends, reader.GetInt64(5)) switch
            {
                ServerSchema.BackendCpu => new CpuBackend(),
                ServerSchema.BackendCpuReference => new CpuReferenceBackend(),
                ServerSchema.BackendVulkan => new VulkanBackend(domains.Value<VulkanProfile>(ServerSchema.VulkanProfiles, reader.GetInt64(6))),
                string other => throw new InvalidOperationException($"backend {other} has no settings"),
            };
            SourceSettings? source = null;
            if (!reader.IsDBNull(7))
            {
                string? transportKind = reader.IsDBNull(8)
                    ? null
                    : domains.Name(ServerSchema.TransportKinds, reader.GetInt64(8));
                TransportSettings? transport = transportKind switch
                {
                    null => null,
                    string kind when kind == SlimProtoTransport.Kind.Kind => new SlimProtoSettings(checked((ushort)reader.GetInt64(9))),
                    string kind when kind == RaatTransport.Kind.Kind => new RaatSettings(),
                    string other => throw new InvalidOperationException($"transport {other} has no settings"),
                };
                string sourceKind = domains.Name(ServerSchema.SourceKinds, reader.GetInt64(7));
                if (!tables.TryGetValue(sourceKind, out SourceSettingsRecords? table))
                    throw new InvalidOperationException($"source {sourceKind} is not registered");
                source = await table.ReadAsync(connection, transaction, settingsId, transport);
            }
            value = new RuntimeSettings(
                reader.GetInt64(1),
                source,
                checked((ulong)reader.GetInt64(2)),
                new EngineSettings
                {
                    MultiThreaded = reader.GetInt64(3) != 0,
                    BufferSamples = reader.IsDBNull(4) ? null : checked((uint)reader.GetInt64(4)),
                    Backend = backend,
                })
            {
                Proposed = reader.IsDBNull(10)
                    ? null
                    : new ProposedSource(
                        domains.Name(ServerSchema.SourceKinds, reader.GetInt64(10)), new Uri(reader.GetString(11))),
            };
        }
        await transaction.CommitAsync();

        string? problem = Problem(value, registered);
        if (problem is not null)
            throw new InvalidOperationException(problem);
        return new SettingsStore(database, registered, tables, settingsId, value);
    }

    /// <summary>
    /// Stores the settings <paramref name="change"/> gives from those in force, if they carry the current revision, and
    /// returns them with the revision incremented. Another source takes the place of the proposed one too.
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
            value = value with
            {
                Revision = expected + 1,
                Proposed = value.Source == this._current.Source ? value.Proposed : null,
            };

            await this.StoreAsync(value, expected);
            this._current = value;
            this.Playback.Publish(PlaybackOf(value));
            return value;
        }
        finally
        {
            this._updateGate.Release();
        }
    }

    /// <summary>
    /// Stores the access a music server renewed. The revision stays: nothing the clients and the playback see changes.
    /// </summary>
    /// <param name="stored">The settings of the source that runs</param>
    /// <param name="renewed">Its settings with the renewed access</param>
    /// <returns>A task that completes once the settings are stored, unless another source took their place</returns>
    public async Task RenewSourceAsync(SourceSettings stored, SourceSettings renewed)
    {
        await this._updateGate.WaitAsync();
        try
        {
            RuntimeSettings current = this._current;
            if (current.Source != stored)
                return;

            RuntimeSettings value = current with { Source = renewed };
            await this.StoreAsync(value, current.Revision);
            this._current = value;
        }
        finally
        {
            this._updateGate.Release();
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Writes <paramref name="value"/> in one transaction: the columns of <c>runtime_settings</c>, if the stored
    /// revision is still <paramref name="expected"/>, then the row of the source in the table of its kind, in the
    /// place of the one of the source in force
    /// </summary>
    /// <param name="value">The settings to store</param>
    /// <param name="expected">The revision the settings were edited from</param>
    /// <exception cref="SettingsUpdateException">The stored revision is no longer <paramref name="expected"/></exception>
    private async Task StoreAsync(RuntimeSettings value, long expected)
    {
        string backend = value.Engine.Backend switch
        {
            CpuBackend => ServerSchema.BackendCpu,
            CpuReferenceBackend => ServerSchema.BackendCpuReference,
            VulkanBackend => ServerSchema.BackendVulkan,
            _ => throw new InvalidOperationException($"backend {value.Engine.Backend} has no column"),
        };
        TransportSettings? transport = value.Source is null ? null : this._records[value.Source.Kind].TransportOf(value.Source);
        ushort? slimProtoPort = transport switch
        {
            null => null,
            SlimProtoSettings slimProto => slimProto.Port,
            RaatSettings => null,
            TransportSettings other => throw new InvalidOperationException($"transport {other.Kind} has no column"),
        };

        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteTransaction transaction = connection.BeginTransaction();
        await using (SqliteCommand update = Command(
            connection,
            transaction,
            @"UPDATE runtime_settings SET revision = $revision, max_pipelines = $max, multi_threaded = $threaded,
                buffer_samples = $buffer, engine_backend_id = $backend, vulkan_profile_id = $profile,
                source_kind_id = $source, transport_kind_id = $transport, slimproto_port = $port,
                proposed_source_kind_id = $proposed, proposed_source_address = $address
            WHERE revision = $expected",
            new CommandParameter("$revision", value.Revision),
            new CommandParameter("$max", checked((long)value.MaxPipelines)),
            new CommandParameter("$threaded", value.Engine.MultiThreaded),
            new CommandParameter("$buffer", value.Engine.BufferSamples),
            new CommandParameter("$backend", this.Domains.Id(ServerSchema.EngineBackends, backend)),
            new CommandParameter("$profile", value.Engine.Backend is VulkanBackend vulkan ? this.Domains.Id(ServerSchema.VulkanProfiles, vulkan.Profile) : null),
            new CommandParameter("$source", value.Source is null ? null : this.Domains.Id(ServerSchema.SourceKinds, value.Source.Kind)),
            new CommandParameter("$transport", transport is null ? null : this.Domains.Id(ServerSchema.TransportKinds, transport.Kind)),
            new CommandParameter("$port", slimProtoPort),
            new CommandParameter(
                "$proposed",
                value.Proposed is null ? null : this.Domains.Id(ServerSchema.SourceKinds, value.Proposed.Kind)),
            new CommandParameter("$address", value.Proposed?.Address.OriginalString),
            new CommandParameter("$expected", expected)))
        {
            if (await update.ExecuteNonQueryAsync() != 1)
                throw new SettingsUpdateException("runtime settings revision is stale", true);
        }
        if (this._current.Source is SourceSettings stored)
            await this._records[stored.Kind].DeleteAsync(connection, transaction, this._settingsId);
        if (value.Source is SourceSettings source)
            await this._records[source.Kind].WriteAsync(connection, transaction, this._settingsId, source);
        await transaction.CommitAsync();
    }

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
