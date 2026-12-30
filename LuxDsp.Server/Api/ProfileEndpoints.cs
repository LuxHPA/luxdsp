// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine;
using LuxDsp.Engine.Players;
using LuxDsp.Engine.Profiles;
using LuxDsp.Server.Live;
using LuxHPA.Api.Json;
using LuxHPA.Common.BaseModels;
using System.Text.Json;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Api;

/// <summary>
/// The profiles: create, read, update and delete, import preview, export and the catalog of element types and
/// limits the editor builds on
/// </summary>
public static class ProfileEndpoints
{
    #region Constants

    /// <summary>
    /// Largest request body that carries a profile document. It holds the export of every document a save accepts:
    /// at most <see cref="SavedDocumentLimit"/> bytes without indentation, written by the interface with an indent of
    /// two spaces and the default escaping.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>The knots of the equalizer curves are the only part without a count limit. A knot has a fixed depth, its
    /// object at an indent of 8 spaces and its two members at 10: the indentation adds 42 bytes to it, four line
    /// breaks, 36 spaces and the space after its two colons. The API writes a number with a decimal point or an
    /// exponent, so the shortest knot, <c>{"frequency_hz":10.0,"gain_db":0.0},</c>, takes 36 bytes and the knots grow
    /// by at most 42/36 of their size.</item>
    /// <item>The rest is bounded by <see cref="ProfileDocument.MaxElements"/>,
    /// <see cref="ProfileDocument.MaxNameCharacters"/>, <see cref="ProfileDocument.MaxIdBytes"/> and the two channels
    /// of the stream. An element takes at most 17 lines, each grown by at most 12 bytes. The escaping adds at most 8
    /// bytes to a character of a name, a character outside the basic plane written as two six-character Unicode
    /// escapes, and 5 to a byte of an id, a character such as the less-than sign written as one six-character Unicode
    /// escape. With the name of the profile this stays under 128 KiB.</item>
    /// </list>
    /// The export takes at most 2 MiB × 78/36 + 128 KiB, under 4.5 MiB, within these 5 MiB.
    /// </remarks>
    public const long DocumentBodyLimit = 5 * 1024 * 1024;

    /// <summary>
    /// Largest document, serialized without indentation, that a save and an import accept
    /// </summary>
    private const int SavedDocumentLimit = 2 * 1024 * 1024;

    #endregion

    #region Public methods

    /// <summary>
    /// Maps the routes of the profiles
    /// </summary>
    /// <param name="api">The group of the public routes</param>
    /// <param name="session">The group of the routes that need a session</param>
    public static void Map(RouteGroupBuilder api, RouteGroupBuilder session)
    {
        // Their paths are also a profile id
        api.MapOtherMethodsNotAllowed("/profiles/import-preview", HttpMethods.Post);
        api.MapOtherMethodsNotAllowed("/profiles/response", HttpMethods.Post);
        api.MapOtherMethodsNotAllowed("/profiles/catalog", HttpMethods.Get, HttpMethods.Head);

        session.MapGetAndHead("/profiles", async (ProfileRepository profiles) =>
            TypedResults.Json((await profiles.ListAsync()).Select(ProfileModels.ToModel).ToList(), ApiJsonContext.Relaxed.ListProfileListing));

        session.MapPost("/profiles", async (HttpContext http, ProfileRepository profiles, PlayerRegistry players, LiveFeed live) =>
        {
            M.ProfileDocument document = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.ProfileDocument, DocumentBodyLimit);
            if (JsonSerializer.SerializeToUtf8Bytes(document, ApiJsonContext.Relaxed.ProfileDocument).Length > SavedDocumentLimit)
                throw ApiError.Unprocessable("profile_too_large", new ErrorParameter("max_bytes", SavedDocumentLimit));
            Profile profile = await profiles.CreateAsync(document.ToDomain());
            players.NotifyProfileChanged(profile.Id, profile.Revision);
            live.NotifyProfilesChanged();
            return TypedResults.Json(profile.ToModel(), ApiJsonContext.Relaxed.AudioProfile, statusCode: StatusCodes.Status201Created);
        });

        session.MapPost("/profiles/import-preview", PreviewImportAsync);

        // The element types of the document with the ranges they accept, members in name order
        session.MapGetAndHead("/profiles/catalog", () => TypedResults.Json(Catalog(), ApiJsonContext.Relaxed.ProfileCatalog));

        session.MapGetAndHead("/profiles/{id}", async (string id, ProfileRepository profiles) =>
            TypedResults.Json((await profiles.GetAsync(id)).ToModel(), ApiJsonContext.Relaxed.AudioProfile));

        session.MapPut("/profiles/{id}", async (string id, HttpContext http, ProfileRepository profiles, PlayerRegistry players, LiveFeed live) =>
        {
            M.ProfileUpdate update = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.ProfileUpdate, DocumentBodyLimit);
            if (JsonSerializer.SerializeToUtf8Bytes(update.Document, ApiJsonContext.Relaxed.ProfileDocument).Length > SavedDocumentLimit)
                throw ApiError.Unprocessable("profile_too_large", new ErrorParameter("max_bytes", SavedDocumentLimit));
            Profile profile = await profiles.UpdateAsync(id, update.Revision, update.Document.ToDomain());
            players.NotifyProfileChanged(profile.Id, profile.Revision);
            live.NotifyProfilesChanged();
            return TypedResults.Json(profile.ToModel(), ApiJsonContext.Relaxed.AudioProfile);
        });

        session.MapDelete("/profiles/{id}", async (string id, ProfileRepository profiles, PlayerRegistry players, LiveFeed live) =>
        {
            // A connected player that had the profile switches to no profile through its assignment, also when the
            // request is aborted: the profile is gone already
            foreach (string playerId in await profiles.DeleteAsync(id))
                await players.AssignProfileAsync(playerId, null, CancellationToken.None);
            players.NotifyProfileChanged(id, null);
            live.NotifyProfilesChanged();
            return TypedResults.NoContent();
        });

        session.MapGetAndHead("/profiles/{id}/export", async (string id, ProfileRepository profiles) =>
            TypedResults.Json((await profiles.GetAsync(id)).Document.ToModel(), ApiJsonContext.Relaxed.ProfileDocument));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The document of the body as it would be imported, with its diagnostic. A document larger than a saved one, a
    /// document of another format or version and the failures of the server fail the request; any other diagnostic is returned with the document, which the
    /// user can still edit
    /// </summary>
    /// <param name="http">The request</param>
    /// <param name="profiles">The stored profiles</param>
    /// <returns>The checked document and its validation</returns>
    private static async Task<IResult> PreviewImportAsync(HttpContext http, ProfileRepository profiles)
    {
        M.ProfileDocument received = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.ProfileDocument, DocumentBodyLimit);
        if (JsonSerializer.SerializeToUtf8Bytes(received, ApiJsonContext.Relaxed.ProfileDocument).Length > SavedDocumentLimit)
            throw ApiError.Unprocessable("profile_too_large", new ErrorParameter("max_bytes", SavedDocumentLimit));
        ProfileDocument document = received.ToDomain();
        document.CheckFormat();
        (ProfileDocument checkedDocument, EngineError? error) = await profiles.CheckAsync(document);

        if (error is not null && error.Outcome != EngineOutcome.Unprocessable && error.Outcome != EngineOutcome.NotFound)
            throw error;
        M.ImportValidation validation;
        if (error is null)
        {
            validation = new M.ImportValidation.Valid();
        }
        else
        {
            validation = new M.ImportValidation.Invalid(new M.ImportError(error.Code, error.Parameters));
        }
        return TypedResults.Json(
            new M.ProfileImportPreview(checkedDocument.ToModel(), validation),
            ApiJsonContext.Relaxed.ProfileImportPreview);
    }

    /// <summary>
    /// The element types of the document with the ranges they accept, members in name order
    /// </summary>
    /// <returns>The catalog</returns>
    private static M.ProfileCatalog Catalog()
    {
        M.ValueRange frequency = new M.ValueRange(ProfileDocument.EqFrequencyHz.Maximum, ProfileDocument.EqFrequencyHz.Minimum);
        M.ValueRange gain = new M.ValueRange(ProfileDocument.EqGainDb.Maximum, ProfileDocument.EqGainDb.Minimum);
        M.ValueRange level = new M.ValueRange(ProfileDocument.LevelDb.Maximum, ProfileDocument.LevelDb.Minimum);

        return new M.ProfileCatalog(
            [
                new M.ElementCatalog(
                    null,
                    null,
                    null,
                    frequency,
                    gain,
                    null,
                    new M.ValueRange(ProfileDocument.EqQ.Maximum, ProfileDocument.EqQ.Minimum),
                    Enum.GetValues<M.EqShape>(),
                    null,
                    "eq"),
                new M.ElementCatalog(null, null, null, null, null, null, null, null, null, "fir"),
                new M.ElementCatalog(null, null, null, null, level, null, null, null, null, "gain"),
                new M.ElementCatalog(
                    null,
                    new M.ValueRange(ProfileDocument.DelayMs.Maximum, ProfileDocument.DelayMs.Minimum),
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    "delay"),
                new M.ElementCatalog(
                    new M.ValueRange(ProfileDocument.CrossfeedCutoffHz.Maximum, ProfileDocument.CrossfeedCutoffHz.Minimum),
                    null,
                    new M.ValueRange(ProfileDocument.CrossfeedFeedDb.Maximum, ProfileDocument.CrossfeedFeedDb.Minimum),
                    null,
                    null,
                    [
                        new M.CrossfeedLevels(ProfileEnumExtensions.BauerLevels.CutoffHz, ProfileEnumExtensions.BauerLevels.FeedDb, M.CrossfeedPreset.Bauer),
                        new M.CrossfeedLevels(ProfileEnumExtensions.ChuMoyLevels.CutoffHz, ProfileEnumExtensions.ChuMoyLevels.FeedDb, M.CrossfeedPreset.ChuMoy),
                        new M.CrossfeedLevels(ProfileEnumExtensions.MeierLevels.CutoffHz, ProfileEnumExtensions.MeierLevels.FeedDb, M.CrossfeedPreset.Meier),
                        new M.CrossfeedLevels(null, null, M.CrossfeedPreset.Custom),
                    ],
                    null,
                    null,
                    null,
                    "crossfeed"),
                new M.ElementCatalog(
                    null,
                    null,
                    null,
                    frequency,
                    gain,
                    null,
                    null,
                    null,
                    new M.ValueRange(ProfileDocument.FirfitTaps.Maximum, ProfileDocument.FirfitTaps.Minimum),
                    "firfit"),
                new M.ElementCatalog(null, null, null, null, null, null, null, null, null, "biquad"),
            ],
            ProfileDocument.FormatName,
            level,
            new M.CatalogLimits(ProfileDocument.MaxElements, ProfileDocument.MaxIdBytes, ProfileDocument.MaxNameCharacters),
            ProfileDocument.SchemaVersion);
    }

    #endregion
}
