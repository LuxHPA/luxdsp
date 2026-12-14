using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Pipeline;
using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Database;
using System.Text.Json;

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
/// Profile persistence in SQLite, with the impulse references of each profile kept alongside
/// </summary>
public sealed class ProfileRepository : SqliteStore
{
    #region Fields

    /// <summary>
    /// The impulses the profiles refer to
    /// </summary>
    private readonly ImpulseLibrary _library;

    /// <summary>
    /// Logger of the repository
    /// </summary>
    private readonly ILogger _logger;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the repository over <paramref name="database"/>, whose profiles refer to the impulses of <paramref name="library"/>
    /// </summary>
    public ProfileRepository(SqliteDatabase database, ImpulseLibrary library, ILogger logger)
        : base(database)
    {
        this._library = library;
        this._logger = logger;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// The saved profiles, by name, each with the registered players it is assigned to
    /// </summary>
    public async Task<List<ProfileListing>> ListAsync()
    {
        await using SqliteConnection connection = await this.OpenAsync();

        // One read transaction: the profiles and their players are of the same moment
        await using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
        List<Profile> profiles = new List<Profile>();
        await using (SqliteCommand command = Command(connection, transaction, "SELECT profile_key, revision, document_json, updated_at FROM profiles"))
        await using (SqliteDataReader reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                profiles.Add(this.ProfileFromRow(reader));
            }
        }

        List<Assignment> assignments = new List<Assignment>();
        await using (SqliteCommand command = Command(
            connection,
            transaction,
            "SELECT r.player_key, r.display_name, p.profile_key FROM registered_players AS r JOIN profiles AS p ON p.id = r.profile_id ORDER BY r.display_name COLLATE NOCASE, r.player_key"))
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
    /// <exception cref="EngineError">The profile does not exist</exception>
    public async Task<Profile> GetAsync(string id)
    {
        await using SqliteConnection connection = await this.OpenAsync();
        await using SqliteCommand command = Command(
            connection,
            null,
            "SELECT profile_key, revision, document_json, updated_at FROM profiles WHERE profile_key = $id",
            new CommandParameter("$id", id));
        await using SqliteDataReader reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? this.ProfileFromRow(reader) : throw EngineError.NotFound("profile");
    }

    /// <summary>
    /// Whether <paramref name="document"/> would save: the error a save would fail with, <see langword="null"/>
    /// when it is valid. Returns the document with its name normalized.
    /// </summary>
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
            long updatedAt;
            await using (SqliteCommand insert = Command(
                connection,
                transaction,
                "INSERT INTO profiles (profile_key, revision, document_json, updated_at) VALUES ($id, 1, $document, unixepoch()) RETURNING updated_at",
                new CommandParameter("$id", id),
                new CommandParameter("$document", JsonSerializer.Serialize(validated.Document, EngineJsonContext.Relaxed.ProfileDocument))))
            {
                updatedAt = (long)(await insert.ExecuteScalarAsync())!;
            }

            await ReplaceReferencesAsync(connection, transaction, id, Compiler.ImpulseIds(validated.Document));
            await transaction.CommitAsync();
            return new Profile(id, 1, validated.Document, DateTimeOffset.FromUnixTimeSeconds(updatedAt));
        }
    }

    /// <summary>
    /// Validates and saves the document if the stored profile is still at <paramref name="revision"/>; otherwise
    /// the update is refused with a conflict.
    /// </summary>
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
            long? updatedAt;
            await using (SqliteCommand update = Command(
                connection,
                transaction,
                "UPDATE profiles SET revision = $next, document_json = $document, updated_at = unixepoch() WHERE profile_key = $id AND revision = $revision RETURNING updated_at",
                new CommandParameter("$next", next),
                new CommandParameter("$document", JsonSerializer.Serialize(validated.Document, EngineJsonContext.Relaxed.ProfileDocument)),
                new CommandParameter("$id", id),
                new CommandParameter("$revision", revision)))
            {
                updatedAt = (long?)await update.ExecuteScalarAsync();
            }

            if (updatedAt is null)
            {
                await using SqliteCommand current = Command(connection, transaction, "SELECT revision FROM profiles WHERE profile_key = $id", new CommandParameter("$id", id));
                if (await current.ExecuteScalarAsync() is long stored)
                    throw EngineError.RevisionConflict(new ErrorParameter("expected", revision), new ErrorParameter("current", stored));

                throw EngineError.NotFound("profile");
            }

            await ReplaceReferencesAsync(connection, transaction, id, Compiler.ImpulseIds(validated.Document));
            await transaction.CommitAsync();
            return new Profile(id, next, validated.Document, DateTimeOffset.FromUnixTimeSeconds(updatedAt.Value));
        }
    }

    /// <summary>
    /// Deletes a profile and removes it from the registered players it is assigned to, which then have no profile
    /// </summary>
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

    /// <summary>
    /// The stored profile <paramref name="id"/> with the impulses it refers to, leased until the resolver is disposed
    /// </summary>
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
    /// The profile of the current row of <paramref name="reader"/>
    /// </summary>
    /// <exception cref="EngineError">The stored document cannot be read</exception>
    private Profile ProfileFromRow(SqliteDataReader reader)
    {
        ProfileDocument document;
        try
        {
            document = JsonSerializer.Deserialize(reader.GetString(2), EngineJsonContext.Relaxed.ProfileDocument)!;
        }
        catch (Exception error)
        {
            if (!(error is JsonException || error is NotSupportedException))
                throw;

            this._logger.LogError("invalid stored profile document error={Error}", error.Message);
            throw EngineError.Internal();
        }

        return new Profile(reader.GetString(0), reader.GetInt64(1), document, DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(3)));
    }

    /// <summary>
    /// Replaces the impulse references of profile <paramref name="profileId"/> with <paramref name="impulseIds"/>
    /// </summary>
    private static async Task ReplaceReferencesAsync(SqliteConnection connection, SqliteTransaction transaction, string profileId, List<string> impulseIds)
    {
        await using (SqliteCommand delete = Command(connection, transaction, "DELETE FROM profile_impulse_refs WHERE profile_id = (SELECT id FROM profiles WHERE profile_key = $id)", new CommandParameter("$id", profileId)))
        {
            await delete.ExecuteNonQueryAsync();
        }

        foreach (string impulseId in impulseIds)
        {
            await using SqliteCommand insert = Command(
                connection,
                transaction,
                "INSERT INTO profile_impulse_refs (profile_id, impulse_id) VALUES ((SELECT id FROM profiles WHERE profile_key = $profile), (SELECT id FROM fir_impulses WHERE impulse_key = $impulse))",
                new CommandParameter("$profile", profileId),
                new CommandParameter("$impulse", impulseId));
            await insert.ExecuteNonQueryAsync();
        }
    }

    #endregion

    #region Nested types

    /// <summary>
    /// A registered player with the profile assigned to it
    /// </summary>
    /// <param name="PlayerId">The player id</param>
    /// <param name="Name">The display name</param>
    /// <param name="ProfileId">The profile assigned to it</param>
    private sealed record Assignment(string PlayerId, string Name, string ProfileId);

    #endregion
}
