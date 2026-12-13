using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Engine;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Players;
using LuxDsp.Engine.Profiles;
using LuxDsp.Server.Api;
using LuxDsp.Server.Data;
using LuxDsp.Server.Live;
using LuxHPA.Api.Json;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The import preview, through its HTTP route, refuses a profile that a save would refuse for its size, and takes the
/// export of any profile a save accepts
/// </summary>
public sealed class ProfileImportTests
{
    #region Constants

    /// <summary>
    /// Largest document, serialized without indentation, that a save and an import accept
    /// </summary>
    private const int SavedDocumentLimit = 2 * 1024 * 1024;

    #endregion

    #region Public methods

    /// <summary>
    /// A profile larger than a saved profile may be is refused by the preview; one that is larger only as an indented
    /// file is previewed
    /// </summary>
    [Fact]
    public async Task PreviewRefusesAProfileLargerThanASavedOne()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"luxdsp-profile-import-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            ProfileRepository profiles = await RepositoryAsync(directory);
            await using WebApplication app = await StartAsync(profiles);
            using HttpClient client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

            byte[] large = CurveDocument(70_000, false);
            Assert.InRange(large.Length, SavedDocumentLimit, ProfileEndpoints.DocumentBodyLimit);
            using HttpResponseMessage refused = await client.PostAsync("/api/profiles/import-preview", new ByteArrayContent(large) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } });
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
            M.ErrorBody error = (await refused.Content.ReadFromJsonAsync(ApiJsonContext.Relaxed.ErrorEnvelope))!.Error;
            Assert.Equal("profile_too_large", error.Code);
            Assert.Equal(SavedDocumentLimit.ToString(CultureInfo.InvariantCulture), error.Params!["max_bytes"]);

            byte[] indented = CurveDocument(40_000, true);
            Assert.InRange(indented.Length, SavedDocumentLimit, ProfileEndpoints.DocumentBodyLimit);
            using HttpResponseMessage previewed = await client.PostAsync("/api/profiles/import-preview", new ByteArrayContent(indented) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } });
            Assert.Equal(HttpStatusCode.OK, previewed.StatusCode);
            M.ProfileImportPreview preview = (await previewed.Content.ReadFromJsonAsync(ApiJsonContext.Relaxed.ProfileImportPreview))!;
            Assert.IsType<M.ImportValidation.Valid>(preview.Validation);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }

    /// <summary>
    /// A profile at the size limit, with the shortest knots and the names and ids that grow most when escaped, exported
    /// indented as the interface does, is imported again and saved
    /// </summary>
    [Fact]
    public async Task ExportOfAProfileAtTheLimitImportsAgain()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"luxdsp-profile-export-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            ProfileRepository profiles = await RepositoryAsync(directory);
            await using WebApplication app = await StartAsync(profiles);
            using HttpClient client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

            string emoji = string.Concat(Enumerable.Repeat("\U0001F600", ProfileDocument.MaxNameCharacters));
            List<M.ProfileElement> elements = new List<M.ProfileElement>();
            for (int index = 1; index < ProfileDocument.MaxElements; index++)
            {
                string id = index.ToString("D3", CultureInfo.InvariantCulture) + new string('<', ProfileDocument.MaxIdBytes - 3);
                elements.Add(new M.GainElement(id, emoji, false, new M.Channels([1, 2]), 0));
            }
            List<M.FirfitKnot> knots = new List<M.FirfitKnot>();
            elements.Add(new M.FirfitElement("curve", emoji, false, knots));
            M.ProfileDocument document = new M.ProfileDocument(ProfileDocument.FormatName, ProfileDocument.SchemaVersion, emoji, true, 0, elements);
            // Each knot of the shortest form adds its JSON and a comma; the first adds no comma
            long size = JsonSerializer.SerializeToUtf8Bytes(document, ApiJsonContext.Relaxed.ProfileDocument).Length - 1;
            for (int frequency = 10; ; frequency++)
            {
                long knot = $"{{\"frequency_hz\":{frequency}.0,\"gain_db\":0.0}},".Length;
                if (size + knot > SavedDocumentLimit)
                    break;
                knots.Add(new M.FirfitKnot(frequency, 0));
                size += knot;
            }
            Assert.InRange(JsonSerializer.SerializeToUtf8Bytes(document, ApiJsonContext.Relaxed.ProfileDocument).Length, SavedDocumentLimit - 64, SavedDocumentLimit);

            ArrayBufferWriter<byte> exported = new ArrayBufferWriter<byte>();
            using (Utf8JsonWriter writer = new Utf8JsonWriter(exported, new JsonWriterOptions { Indented = true, IndentSize = 2 }))
            {
                JsonSerializer.Serialize(writer, document, ApiJsonContext.Default.ProfileDocument);
            }
            Assert.InRange(exported.WrittenCount, 2 * SavedDocumentLimit, ProfileEndpoints.DocumentBodyLimit);

            using HttpResponseMessage previewed = await client.PostAsync("/api/profiles/import-preview", new ByteArrayContent(exported.WrittenSpan.ToArray()) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } });
            Assert.Equal(HttpStatusCode.OK, previewed.StatusCode);
            M.ProfileImportPreview preview = (await previewed.Content.ReadFromJsonAsync(ApiJsonContext.Relaxed.ProfileImportPreview))!;
            Assert.IsType<M.ImportValidation.Valid>(preview.Validation);
            Profile saved = await profiles.CreateAsync(preview.Document.ToDomain());
            Assert.Equal(knots.Count, Assert.IsType<FirfitElement>(saved.Document.Elements[^1]).Knots.Count);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, true);
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The profiles of a new database in <paramref name="directory"/>, without SoX
    /// </summary>
    /// <param name="directory">The data directory</param>
    /// <returns>The profiles</returns>
    private static async Task<ProfileRepository> RepositoryAsync(string directory)
    {
        Database database = new Database(Path.Combine(directory, "luxdsp.sqlite3"));
        await Schema.CreateAsync(database);
        SoxEngine sox = await SoxEngine.VerifyAsync(Path.Combine(directory, "missing-sox"), CancellationToken.None);
        return new ProfileRepository(database, new ImpulseLibrary(database, directory, sox, NullLogger.Instance), NullLogger.Instance);
    }

    /// <summary>
    /// A server on a free loopback port with the profile routes and the error writing of the API, without sessions.
    /// The players and the live feed are registered for the other routes and never built.
    /// </summary>
    /// <param name="profiles">The profiles</param>
    /// <returns>The started server</returns>
    private static async Task<WebApplication> StartAsync(ProfileRepository profiles)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(profiles);
        builder.Services.AddSingleton<PlayerRegistry>(_ => throw new InvalidOperationException("not used by the import"));
        builder.Services.AddSingleton<LiveFeed>(_ => throw new InvalidOperationException("not used by the import"));
        WebApplication app = builder.Build();
        app.UseRouting();
        app.UseMiddleware<ApiErrorMiddleware>();
        RouteGroupBuilder api = app.MapGroup("/api");
        ProfileEndpoints.Map(api, api);
        await app.StartAsync();
        return app;
    }

    /// <summary>
    /// A profile with one equalizer curve of <paramref name="knots"/> knots
    /// </summary>
    /// <param name="knots">The knots of the curve</param>
    /// <param name="indented">Whether the JSON is indented, as an exported file</param>
    /// <returns>The JSON of the profile</returns>
    private static byte[] CurveDocument(int knots, bool indented)
    {
        using MemoryStream json = new MemoryStream();
        using (Utf8JsonWriter writer = new Utf8JsonWriter(json, new JsonWriterOptions { Indented = indented, IndentSize = 2 }))
        {
            writer.WriteStartObject();
            writer.WriteString("format", ProfileDocument.FormatName);
            writer.WriteNumber("version", ProfileDocument.SchemaVersion);
            writer.WriteString("name", "Curve");
            writer.WriteBoolean("auto_headroom", true);
            writer.WriteNumber("headroom_db", 0);
            writer.WriteStartArray("elements");
            writer.WriteStartObject();
            writer.WriteString("id", "curve");
            writer.WriteString("name", "Curve");
            writer.WriteBoolean("bypass", false);
            writer.WriteString("type", "firfit");
            writer.WriteStartArray("knots");
            for (int index = 0; index < knots; index++)
            {
                writer.WriteStartObject();
                writer.WriteNumber("frequency_hz", 20.0 + index * 0.25);
                writer.WriteNumber("gain_db", 0.5);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return json.ToArray();
    }

    #endregion
}
