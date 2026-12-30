// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.Data.Sqlite;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Pipeline;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;

namespace LuxDsp.Engine.Profiles;

/// <summary>
/// A saved profile document with its optimistic-concurrency revision
/// </summary>
/// <param name="Id">The id</param>
/// <param name="Revision">Increases by one at every save, from 1</param>
/// <param name="Document">The document</param>
/// <param name="UpdatedAt">The last save, in UTC</param>
public sealed record Profile(string Id, long Revision, ProfileDocument Document, DateTimeOffset UpdatedAt);

/// <summary>
/// A profile as listed by the API, with the players it is assigned to
/// </summary>
/// <param name="Id">The id</param>
/// <param name="Revision">Increases by one at every save, from 1</param>
/// <param name="Document">The document</param>
/// <param name="UpdatedAt">The last save, in UTC</param>
/// <param name="Players">The registered players the profile is assigned to, connected or not</param>
public sealed record ProfileListing(string Id, long Revision, ProfileDocument Document, DateTimeOffset UpdatedAt, IReadOnlyList<PlayerRef> Players);

/// <summary>
/// Id and display name of a registered player
/// </summary>
/// <param name="Id">The player id</param>
/// <param name="Name">The display name</param>
public sealed record PlayerRef(string Id, string Name);

/// <summary>
/// The outcome of checking a document as a save would
/// </summary>
/// <param name="Document">The document with its name normalized</param>
/// <param name="Error">The error a save would fail with; <see langword="null"/> when the document is valid</param>
public sealed record ProfileCheck(ProfileDocument Document, EngineError? Error);

/// <summary>
/// Profile persistence in SQLite: the profile in <c>profiles</c>, its chain in <c>profile_elements</c> with the
/// channels of each element and the table of its type; a FIR element refers to its impulse
/// </summary>
public sealed class ProfileRepository : SqliteStore
{
    #region Fields

    /// <summary>
    /// The impulses the profiles refer to
    /// </summary>
    private readonly ImpulseLibrary _library;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the repository over <paramref name="database"/>, whose profiles refer to the impulses of <paramref name="library"/>
    /// </summary>
    /// <param name="database">The database</param>
    /// <param name="library">The impulses the profiles refer to</param>
    public ProfileRepository(SqliteDatabase database, ImpulseLibrary library)
        : base(database)
    {
        this._library = library;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The saved profiles, by name, each with the registered players it is assigned to
    /// </summary>
    /// <returns>The profiles with their players</returns>
    public async Task<List<ProfileListing>> ListAsync()
    {
        await using SqliteConnection connection = await this.OpenAsync();

        // One read transaction: the profiles and their players are of the same moment
        await using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        List<Profile> profiles = await this.ReadProfilesAsync(connection, transaction, null);

        List<Assignment> assignments = new List<Assignment>();
        await using (SqliteCommand command = Command(
            connection,
            transaction,
            "SELECT r.player_key, COALESCE(r.display_name, r.player_key), p.profile_key FROM registered_players AS r JOIN profiles AS p ON p.id = r.profile_id ORDER BY COALESCE(r.display_name, r.player_key) COLLATE NOCASE, r.player_key"))
        await using (SqliteDataReader reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                assignments.Add(new Assignment(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            }
        }

        return profiles
            .Select(profile => new ProfileListing(
                profile.Id,
                profile.Revision,
                profile.Document,
                profile.UpdatedAt,
                assignments.Where(player => player.ProfileId == profile.Id)
                    .Select(player => new PlayerRef(player.PlayerId, player.Name))
                    .ToList()))
            .OrderBy(profile => profile.Document.Name.ToLowerInvariant(), StringComparer.Ordinal)
            .ThenBy(profile => profile.Id, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The saved profile <paramref name="id"/>
    /// </summary>
    /// <param name="id">The profile</param>
    /// <returns>The profile</returns>
    /// <exception cref="EngineError">The profile does not exist</exception>
    public async Task<Profile> GetAsync(string id)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        // One read transaction: the profile and its chain are of the same save
        await using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        List<Profile> profiles = await this.ReadProfilesAsync(connection, transaction, id);
        return profiles.Count == 1 ? profiles[0] : throw EngineError.NotFound("profile");
    }

    /// <summary>
    /// Whether <paramref name="document"/> would save: the error a save would fail with, <see langword="null"/>
    /// when it is valid. Returns the document with its name normalized.
    /// </summary>
    /// <param name="document">The document to check</param>
    /// <returns>The document with its name normalized and the error a save would fail with</returns>
    public async Task<ProfileCheck> CheckAsync(ProfileDocument document)
    {
        try
        {
            LoadedProfile validated = await this.ValidateAsync(document);
            validated.Resolver.Dispose();
            return new ProfileCheck(validated.Document, null);
        }
        catch (EngineError error)
        {
            // The name is trimmed once it passes its own check, as a save trims it
            string? name = document.TrimmedName();
            ProfileDocument named = name is null ? document : document with { Name = name };
            return new ProfileCheck(named, error);
        }
    }

    /// <summary>
    /// Validates and saves a new profile at revision 1
    /// </summary>
    /// <param name="document">The document to save</param>
    /// <returns>The saved profile</returns>
    /// <exception cref="EngineError">The document is invalid</exception>
    public async Task<Profile> CreateAsync(ProfileDocument document)
    {
        // The leases keep the impulses from being deleted until the references are committed
        LoadedProfile validated = await this.ValidateAsync(document);
        using (validated.Resolver)
        {
            string id = Guid.NewGuid().ToString();
            await using SqliteConnection connection = await this.OpenAsync();
            await using SqliteTransaction transaction = connection.BeginTransaction();
            long profileId;
            long updatedAt;
            await using (SqliteCommand insert = Command(
                connection,
                transaction,
                @"INSERT INTO profiles (profile_key, revision, name, auto_headroom, headroom_db, updated_at)
                VALUES ($id, 1, $name, $autoHeadroom, $headroom, unixepoch()) RETURNING id, updated_at",
                new CommandParameter("$id", id),
                new CommandParameter("$name", validated.Document.Name),
                new CommandParameter("$autoHeadroom", validated.Document.AutoHeadroom),
                new CommandParameter("$headroom", validated.Document.HeadroomDb)))
            await using (SqliteDataReader reader = await insert.ExecuteReaderAsync())
            {
                await reader.ReadAsync();
                profileId = reader.GetInt64(0);
                updatedAt = reader.GetInt64(1);
            }

            await this.WriteElementsAsync(connection, transaction, profileId, validated.Document.Elements);
            await transaction.CommitAsync();
            return new Profile(id, 1, validated.Document, DateTimeOffset.FromUnixTimeSeconds(updatedAt));
        }
    }

    /// <summary>
    /// Validates and saves the document if the stored profile is still at <paramref name="revision"/>; otherwise
    /// the update is refused with a conflict.
    /// </summary>
    /// <param name="id">The profile</param>
    /// <param name="revision">The revision the document was edited from</param>
    /// <param name="document">The document to save</param>
    /// <returns>The saved profile, at the next revision</returns>
    /// <exception cref="EngineError">The document is invalid, the profile does not exist or changed</exception>
    public async Task<Profile> UpdateAsync(string id, long revision, ProfileDocument document)
    {
        if (revision < 1)
            throw EngineError.BadRequest(new ErrorParameter("field", "revision"));

        LoadedProfile validated = await this.ValidateAsync(document);
        using (validated.Resolver)
        {
            if (revision == long.MaxValue)
                throw EngineError.BadRequest(new ErrorParameter("field", "revision"));

            long next = revision + 1;
            await using SqliteConnection connection = await this.OpenAsync();
            await using SqliteTransaction transaction = connection.BeginTransaction();
            long? profileId = null;
            long updatedAt = 0;
            await using (SqliteCommand update = Command(
                connection,
                transaction,
                @"UPDATE profiles SET revision = $next, name = $name, auto_headroom = $autoHeadroom, headroom_db = $headroom,
                    updated_at = unixepoch()
                WHERE profile_key = $id AND revision = $revision RETURNING id, updated_at",
                new CommandParameter("$next", next),
                new CommandParameter("$name", validated.Document.Name),
                new CommandParameter("$autoHeadroom", validated.Document.AutoHeadroom),
                new CommandParameter("$headroom", validated.Document.HeadroomDb),
                new CommandParameter("$id", id),
                new CommandParameter("$revision", revision)))
            await using (SqliteDataReader reader = await update.ExecuteReaderAsync())
            {
                if (await reader.ReadAsync())
                {
                    profileId = reader.GetInt64(0);
                    updatedAt = reader.GetInt64(1);
                }
            }

            if (profileId is null)
            {
                await using SqliteCommand current = Command(connection, transaction, "SELECT revision FROM profiles WHERE profile_key = $id", new CommandParameter("$id", id));
                if (await current.ExecuteScalarAsync() is long stored)
                    throw EngineError.RevisionConflict(new ErrorParameter("expected", revision), new ErrorParameter("current", stored));

                throw EngineError.NotFound("profile");
            }

            await this.WriteElementsAsync(connection, transaction, profileId.Value, validated.Document.Elements);
            await transaction.CommitAsync();
            return new Profile(id, next, validated.Document, DateTimeOffset.FromUnixTimeSeconds(updatedAt));
        }
    }

    /// <summary>
    /// Deletes a profile and removes it from the registered players it is assigned to, which then have no profile
    /// </summary>
    /// <param name="id">The profile</param>
    /// <returns>The ids of the players the profile was assigned to</returns>
    /// <exception cref="EngineError">The profile does not exist</exception>
    public async Task<IReadOnlyList<string>> DeleteAsync(string id)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteTransaction transaction = connection.BeginTransaction();
        List<string> players = new List<string>();
        await using (SqliteCommand cleared = Command(
            connection,
            transaction,
            "UPDATE registered_players SET profile_id = NULL WHERE profile_id = (SELECT id FROM profiles WHERE profile_key = $id) RETURNING player_key",
            new CommandParameter("$id", id)))
        await using (SqliteDataReader reader = await cleared.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
                players.Add(reader.GetString(0));
        }

        await using (SqliteCommand delete = Command(connection, transaction, "DELETE FROM profiles WHERE profile_key = $id", new CommandParameter("$id", id)))
        {
            if (await delete.ExecuteNonQueryAsync() == 0)
                throw EngineError.NotFound("profile");
        }

        await transaction.CommitAsync();
        return players;
    }

    #endregion

    #region Internal methods

    /// <summary>
    /// The stored profile <paramref name="id"/> with the impulses it refers to, leased until the resolver is disposed
    /// </summary>
    /// <param name="id">The profile</param>
    /// <returns>The document and the resolver of its impulses</returns>
    /// <exception cref="InvalidOperationException">The profile cannot be read, or no longer validates</exception>
    internal async Task<LoadedProfile> LoadAsync(string id)
    {
        ProfileDocument document;
        try
        {
            document = (await this.GetAsync(id)).Document;
        }
        catch (EngineError error)
        {
            throw new InvalidOperationException($"assigned profile cannot be read: {error.Message}", error);
        }

        try
        {
            return await this.ValidateAsync(document);
        }
        catch (EngineError error)
        {
            throw new InvalidOperationException($"stored profile is invalid: {error.Message}", error);
        }
    }

    /// <summary>
    /// Structural checks plus the impulses the document refers to. Returns the document with its name normalized,
    /// and the impulses it refers to, leased until the resolver is disposed.
    /// </summary>
    /// <param name="document">The document to validate</param>
    /// <returns>The document with its name normalized and the resolver of its impulses</returns>
    /// <exception cref="EngineError">The document is invalid</exception>
    internal async Task<LoadedProfile> ValidateAsync(ProfileDocument document)
    {
        document = document.Validate(PipelineFormat.OutputChannels);
        ImpulseResolver resolver = await this._library.ResolverForIdsAsync(Compiler.ImpulseIds(document));
        try
        {
            Compiler.ValidateImpulses(document, PipelineFormat.OutputChannels, resolver);
        }
        catch
        {
            resolver.Dispose();
            throw;
        }

        return new LoadedProfile(document, resolver);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The profile <paramref name="id"/>, or every profile when it is <see langword="null"/>, with one query per table
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The read transaction</param>
    /// <param name="id">The profile; <see langword="null"/> for all</param>
    /// <returns>The profiles</returns>
    private async Task<List<Profile>> ReadProfilesAsync(SqliteConnection connection, SqliteTransaction transaction, string? id)
    {
        Dictionary<long, List<ushort>> channelLists = new Dictionary<long, List<ushort>>();
        await ReadRowsAsync(
            connection,
            transaction,
            @"SELECT c.element_id, c.channel FROM profile_element_channels AS c
            JOIN profile_elements AS e ON e.id = c.element_id JOIN profiles AS p ON p.id = e.profile_id
            WHERE $id IS NULL OR p.profile_key = $id ORDER BY c.element_id, c.position",
            id,
            reader =>
            {
                if (!channelLists.TryGetValue(reader.GetInt64(0), out List<ushort>? list))
                {
                    list = [];
                    channelLists[reader.GetInt64(0)] = list;
                }
                list.Add(checked((ushort)reader.GetInt64(1)));
            });

        // The elements in chain order, with their channels; the table of their type gives the rest
        List<ElementRow> rows = new List<ElementRow>();
        await ReadRowsAsync(
            connection,
            transaction,
            @"SELECT e.id, e.profile_id, e.element_key, e.name, e.bypass, e.all_channels FROM profile_elements AS e
            JOIN profiles AS p ON p.id = e.profile_id
            WHERE $id IS NULL OR p.profile_key = $id ORDER BY e.profile_id, e.position",
            id,
            reader =>
            {
                Channels? channels = null;
                if (!reader.IsDBNull(5))
                    channels = reader.GetInt64(5) != 0 ? Channels.All : new Channels(channelLists.GetValueOrDefault(reader.GetInt64(0)) ?? []);
                rows.Add(new ElementRow(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetInt64(4) != 0, channels));
            });
        Dictionary<long, ElementRow> byId = rows.ToDictionary(row => row.Id);

        Dictionary<long, Element> typed = new Dictionary<long, Element>();
        await ReadRowsAsync(
            connection,
            transaction,
            @"SELECT t.element_id, t.eq_shape_id, t.frequency_hz, t.q, t.gain_db FROM profile_eq_elements AS t
            JOIN profile_elements AS e ON e.id = t.element_id JOIN profiles AS p ON p.id = e.profile_id
            WHERE $id IS NULL OR p.profile_key = $id",
            id,
            reader =>
            {
                ElementRow row = byId[reader.GetInt64(0)];
                typed[row.Id] = new EqElement(
                    row.Key,
                    row.Name,
                    row.Bypass,
                    row.Channels!,
                    this.Domains.Value<EqShape>(EngineSchema.EqShapes, reader.GetInt64(1)),
                    reader.GetDouble(2),
                    reader.GetDouble(3),
                    reader.IsDBNull(4) ? null : reader.GetDouble(4));
            });
        await ReadRowsAsync(
            connection,
            transaction,
            @"SELECT t.element_id, i.impulse_key FROM profile_fir_elements AS t JOIN fir_impulses AS i ON i.id = t.impulse_id
            JOIN profile_elements AS e ON e.id = t.element_id JOIN profiles AS p ON p.id = e.profile_id
            WHERE $id IS NULL OR p.profile_key = $id",
            id,
            reader =>
            {
                ElementRow row = byId[reader.GetInt64(0)];
                typed[row.Id] = new FirElement(row.Key, row.Name, row.Bypass, reader.GetString(1));
            });
        await ReadRowsAsync(
            connection,
            transaction,
            @"SELECT t.element_id, t.gain_db FROM profile_gain_elements AS t
            JOIN profile_elements AS e ON e.id = t.element_id JOIN profiles AS p ON p.id = e.profile_id
            WHERE $id IS NULL OR p.profile_key = $id",
            id,
            reader =>
            {
                ElementRow row = byId[reader.GetInt64(0)];
                typed[row.Id] = new GainElement(row.Key, row.Name, row.Bypass, row.Channels!, reader.GetDouble(1));
            });
        await ReadRowsAsync(
            connection,
            transaction,
            @"SELECT t.element_id, t.delay_ms FROM profile_delay_elements AS t
            JOIN profile_elements AS e ON e.id = t.element_id JOIN profiles AS p ON p.id = e.profile_id
            WHERE $id IS NULL OR p.profile_key = $id",
            id,
            reader =>
            {
                ElementRow row = byId[reader.GetInt64(0)];
                typed[row.Id] = new DelayElement(row.Key, row.Name, row.Bypass, row.Channels!, reader.GetDouble(1));
            });
        await ReadRowsAsync(
            connection,
            transaction,
            @"SELECT t.element_id, t.crossfeed_preset_id, t.cutoff_hz, t.feed_db FROM profile_crossfeed_elements AS t
            JOIN profile_elements AS e ON e.id = t.element_id JOIN profiles AS p ON p.id = e.profile_id
            WHERE $id IS NULL OR p.profile_key = $id",
            id,
            reader =>
            {
                ElementRow row = byId[reader.GetInt64(0)];
                typed[row.Id] = new CrossfeedElement(
                    row.Key,
                    row.Name,
                    row.Bypass,
                    this.Domains.Value<CrossfeedPreset>(EngineSchema.CrossfeedPresets, reader.GetInt64(1)),
                    reader.GetDouble(2),
                    reader.GetDouble(3));
            });
        Dictionary<long, List<FirfitKnot>> knots = new Dictionary<long, List<FirfitKnot>>();
        await ReadRowsAsync(
            connection,
            transaction,
            @"SELECT t.element_id, t.frequency_hz, t.gain_db FROM profile_firfit_knots AS t
            JOIN profile_elements AS e ON e.id = t.element_id JOIN profiles AS p ON p.id = e.profile_id
            WHERE $id IS NULL OR p.profile_key = $id ORDER BY t.element_id, t.position",
            id,
            reader =>
            {
                if (!knots.TryGetValue(reader.GetInt64(0), out List<FirfitKnot>? list))
                {
                    list = [];
                    knots[reader.GetInt64(0)] = list;
                }
                list.Add(new FirfitKnot(reader.GetDouble(1), reader.GetDouble(2)));
            });
        await ReadRowsAsync(
            connection,
            transaction,
            @"SELECT t.element_id, t.taps FROM profile_firfit_elements AS t
            JOIN profile_elements AS e ON e.id = t.element_id JOIN profiles AS p ON p.id = e.profile_id
            WHERE $id IS NULL OR p.profile_key = $id",
            id,
            reader =>
            {
                ElementRow row = byId[reader.GetInt64(0)];
                typed[row.Id] = new FirfitElement(row.Key, row.Name, row.Bypass, knots.GetValueOrDefault(row.Id) ?? [], checked((uint)reader.GetInt64(1)));
            });
        await ReadRowsAsync(
            connection,
            transaction,
            @"SELECT t.element_id, t.b0, t.b1, t.b2, t.a0, t.a1, t.a2 FROM profile_biquad_elements AS t
            JOIN profile_elements AS e ON e.id = t.element_id JOIN profiles AS p ON p.id = e.profile_id
            WHERE $id IS NULL OR p.profile_key = $id",
            id,
            reader =>
            {
                ElementRow row = byId[reader.GetInt64(0)];
                typed[row.Id] = new BiquadElement(
                    row.Key,
                    row.Name,
                    row.Bypass,
                    row.Channels!,
                    reader.GetDouble(1),
                    reader.GetDouble(2),
                    reader.GetDouble(3),
                    reader.GetDouble(4),
                    reader.GetDouble(5),
                    reader.GetDouble(6));
            });

        ILookup<long, Element> chains = rows.ToLookup(row => row.ProfileId, row => typed[row.Id]);
        List<Profile> profiles = new List<Profile>();
        await ReadRowsAsync(
            connection,
            transaction,
            @"SELECT p.id, p.profile_key, p.revision, p.name, p.auto_headroom, p.headroom_db, p.updated_at FROM profiles AS p
            WHERE $id IS NULL OR p.profile_key = $id",
            id,
            reader =>
            {
                ProfileDocument document = new ProfileDocument(
                    ProfileDocument.FormatName,
                    ProfileDocument.SchemaVersion,
                    reader.GetString(3),
                    reader.GetInt64(4) != 0,
                    reader.GetDouble(5),
                    [.. chains[reader.GetInt64(0)]]);
                profiles.Add(new Profile(reader.GetString(1), reader.GetInt64(2), document, DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(6))));
            });
        return profiles;
    }

    /// <summary>
    /// Runs the query <paramref name="text"/> with the profile <paramref name="id"/> and passes each row to
    /// <paramref name="read"/>
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The read transaction</param>
    /// <param name="text">The query, with the parameter <c>$id</c></param>
    /// <param name="id">The profile; <see langword="null"/> for all</param>
    /// <param name="read">Reads the row the reader is positioned on</param>
    private static async Task ReadRowsAsync(SqliteConnection connection, SqliteTransaction transaction, string text, string? id, Action<SqliteDataReader> read)
    {
        await using SqliteCommand command = Command(connection, transaction, text, new CommandParameter("$id", id));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            read(reader);
    }

    /// <summary>
    /// Replaces the chain of the profile <paramref name="profileId"/> with <paramref name="elements"/>: the stored
    /// elements go, with their channels and the rows of their types, and the new ones are written in chain order
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="transaction">The transaction of the save</param>
    /// <param name="profileId">The id of the row of the profile</param>
    /// <param name="elements">The chain</param>
    private async Task WriteElementsAsync(SqliteConnection connection, SqliteTransaction transaction, long profileId, IReadOnlyList<Element> elements)
    {
        await using (SqliteCommand delete = Command(connection, transaction, "DELETE FROM profile_elements WHERE profile_id = $profile", new CommandParameter("$profile", profileId)))
            await delete.ExecuteNonQueryAsync();

        for (int position = 0; position < elements.Count; position++)
        {
            Element element = elements[position];
            string type = element switch
            {
                EqElement => EngineSchema.ElementEq,
                FirElement => EngineSchema.ElementFir,
                GainElement => EngineSchema.ElementGain,
                DelayElement => EngineSchema.ElementDelay,
                CrossfeedElement => EngineSchema.ElementCrossfeed,
                FirfitElement => EngineSchema.ElementFirfit,
                BiquadElement => EngineSchema.ElementBiquad,
                _ => throw new InvalidOperationException("unknown element type"),
            };
            Channels? channels = element switch
            {
                EqElement eq => eq.Channels,
                GainElement gain => gain.Channels,
                DelayElement delay => delay.Channels,
                BiquadElement biquad => biquad.Channels,
                _ => null,
            };
            long elementId;
            await using (SqliteCommand insert = Command(
                connection,
                transaction,
                @"INSERT INTO profile_elements (profile_id, position, element_key, name, bypass, element_type_id, all_channels)
                VALUES ($profile, $position, $key, $name, $bypass, $type, $all) RETURNING id",
                new CommandParameter("$profile", profileId),
                new CommandParameter("$position", position),
                new CommandParameter("$key", element.Id),
                new CommandParameter("$name", element.Name),
                new CommandParameter("$bypass", element.Bypass),
                new CommandParameter("$type", this.Domains.Id(EngineSchema.ElementTypes, type)),
                new CommandParameter("$all", channels is null ? null : channels.List is null)))
            {
                elementId = (long)(await insert.ExecuteScalarAsync())!;
            }

            IReadOnlyList<ushort> listed = channels?.List ?? [];
            for (int index = 0; index < listed.Count; index++)
            {
                await using SqliteCommand channel = Command(
                    connection,
                    transaction,
                    "INSERT INTO profile_element_channels (element_id, position, channel) VALUES ($element, $position, $channel)",
                    new CommandParameter("$element", elementId),
                    new CommandParameter("$position", index),
                    new CommandParameter("$channel", listed[index]));
                await channel.ExecuteNonQueryAsync();
            }

            if (element is FirfitElement firfit)
            {
                for (int index = 0; index < firfit.Knots.Count; index++)
                {
                    await using SqliteCommand knot = Command(
                        connection,
                        transaction,
                        "INSERT INTO profile_firfit_knots (element_id, position, frequency_hz, gain_db) VALUES ($element, $position, $frequency, $gain)",
                        new CommandParameter("$element", elementId),
                        new CommandParameter("$position", index),
                        new CommandParameter("$frequency", firfit.Knots[index].FrequencyHz),
                        new CommandParameter("$gain", firfit.Knots[index].GainDb));
                    await knot.ExecuteNonQueryAsync();
                }
            }

            await using SqliteCommand typed = element switch
            {
                EqElement eq => Command(
                    connection,
                    transaction,
                    "INSERT INTO profile_eq_elements (element_id, eq_shape_id, frequency_hz, q, gain_db) VALUES ($element, $shape, $frequency, $q, $gain)",
                    new CommandParameter("$element", elementId),
                    new CommandParameter("$shape", this.Domains.Id(EngineSchema.EqShapes, eq.Shape)),
                    new CommandParameter("$frequency", eq.FrequencyHz),
                    new CommandParameter("$q", eq.Q),
                    new CommandParameter("$gain", eq.GainDb)),
                // The impulse stays leased by the validation until the commit
                FirElement fir => Command(
                    connection,
                    transaction,
                    "INSERT INTO profile_fir_elements (element_id, impulse_id) VALUES ($element, (SELECT id FROM fir_impulses WHERE impulse_key = $impulse))",
                    new CommandParameter("$element", elementId),
                    new CommandParameter("$impulse", fir.ImpulseId)),
                GainElement gain => Command(
                    connection,
                    transaction,
                    "INSERT INTO profile_gain_elements (element_id, gain_db) VALUES ($element, $gain)",
                    new CommandParameter("$element", elementId),
                    new CommandParameter("$gain", gain.GainDb)),
                DelayElement delay => Command(
                    connection,
                    transaction,
                    "INSERT INTO profile_delay_elements (element_id, delay_ms) VALUES ($element, $delay)",
                    new CommandParameter("$element", elementId),
                    new CommandParameter("$delay", delay.DelayMs)),
                CrossfeedElement crossfeed => Command(
                    connection,
                    transaction,
                    "INSERT INTO profile_crossfeed_elements (element_id, crossfeed_preset_id, cutoff_hz, feed_db) VALUES ($element, $preset, $cutoff, $feed)",
                    new CommandParameter("$element", elementId),
                    new CommandParameter("$preset", this.Domains.Id(EngineSchema.CrossfeedPresets, crossfeed.Preset)),
                    new CommandParameter("$cutoff", crossfeed.CutoffHz),
                    new CommandParameter("$feed", crossfeed.FeedDb)),
                FirfitElement curve => Command(
                    connection,
                    transaction,
                    "INSERT INTO profile_firfit_elements (element_id, taps) VALUES ($element, $taps)",
                    new CommandParameter("$element", elementId),
                    new CommandParameter("$taps", (long)curve.Taps)),
                BiquadElement biquad => Command(
                    connection,
                    transaction,
                    "INSERT INTO profile_biquad_elements (element_id, b0, b1, b2, a0, a1, a2) VALUES ($element, $b0, $b1, $b2, $a0, $a1, $a2)",
                    new CommandParameter("$element", elementId),
                    new CommandParameter("$b0", biquad.B0),
                    new CommandParameter("$b1", biquad.B1),
                    new CommandParameter("$b2", biquad.B2),
                    new CommandParameter("$a0", biquad.A0),
                    new CommandParameter("$a1", biquad.A1),
                    new CommandParameter("$a2", biquad.A2)),
                _ => throw new InvalidOperationException("unknown element type"),
            };
            await typed.ExecuteNonQueryAsync();
        }
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// A registered player with the profile assigned to it
    /// </summary>
    /// <param name="PlayerId">The player id</param>
    /// <param name="Name">The display name</param>
    /// <param name="ProfileId">The profile assigned to it</param>
    private sealed record Assignment(string PlayerId, string Name, string ProfileId);

    /// <summary>
    /// A row of <c>profile_elements</c>
    /// </summary>
    /// <param name="Id">The id of the row</param>
    /// <param name="ProfileId">The id of the row of its profile</param>
    /// <param name="Key">The id of the element in the document</param>
    /// <param name="Name">The name the user gave the element</param>
    /// <param name="Bypass">Whether the element is bypassed</param>
    /// <param name="Channels">The channels of the types that have them; <see langword="null"/> for the others</param>
    private sealed record ElementRow(long Id, long ProfileId, string Key, string Name, bool Bypass, Channels? Channels);

    #endregion
}
