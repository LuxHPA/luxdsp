using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Engine;
using LuxDsp.Server.Data;
using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxDsp.Sources.Lms;
using LuxDsp.Sources.Roon;
using LuxDsp.Transports.SlimProto;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The JSON of the stored runtime settings, composed from the registered sources
/// </summary>
public sealed class SettingsJsonTests
{
    #region Static fields

    /// <summary>
    /// The JSON of the settings for the sources of the server
    /// </summary>
    private static readonly JsonTypeInfo<RuntimeSettings> s_json = SettingsJson.For(Providers());

    #endregion

    #region Public methods

    /// <summary>
    /// The settings of every source, with and without its control, over every transport it takes
    /// </summary>
    public static TheoryData<SourceSettings> Sources => new TheoryData<SourceSettings>
    {
        new LmsSourceSettings("192.168.1.10", new SlimProtoSettings(3483), new LmsControlSettings(9000, new Credentials("user", "secret"))),
        new LmsSourceSettings("lms.local", new SlimProtoSettings(3483), new LmsControlSettings(9000, null)),
        new LmsSourceSettings("lms.local", new SlimProtoSettings(3484), null),
        new RoonSourceSettings("192.168.1.20", new SlimProtoSettings(3483), new RoonControlSettings("0a1b2c")),
        new RoonSourceSettings("roon.local", new SlimProtoSettings(3483), null),
    };

    /// <summary>
    /// The settings of a source come back from their JSON equal, with the kinds of the source and of the transport
    /// </summary>
    /// <param name="source">The settings of the source</param>
    [Theory]
    [MemberData(nameof(Sources))]
    public void TheSettingsOfEverySourceGoAndComeBack(SourceSettings source)
    {
        RuntimeSettings settings = Settings(source);

        string json = JsonSerializer.Serialize(settings, s_json);

        Assert.Equal(settings, JsonSerializer.Deserialize(json, s_json));
        Assert.Contains($"\"kind\":\"{source.Kind}\"", json);
        Assert.Contains("\"kind\":\"slimproto\"", json);
    }

    /// <summary>
    /// The stored document names the members of the settings in snake case, with their kinds
    /// </summary>
    [Fact]
    public void TheStoredDocumentHasTheShapeOfTheSettings()
    {
        RuntimeSettings settings = Settings(
            new LmsSourceSettings("192.168.1.10", new SlimProtoSettings(3483), new LmsControlSettings(9000, null)));

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(settings, s_json));
        JsonElement source = document.RootElement.GetProperty("source");

        Assert.Equal("lms", source.GetProperty("kind").GetString());
        Assert.Equal("192.168.1.10", source.GetProperty("host").GetString());
        Assert.Equal("slimproto", source.GetProperty("transport").GetProperty("kind").GetString());
        Assert.Equal(3483, source.GetProperty("transport").GetProperty("port").GetInt32());
        Assert.Equal(9000, source.GetProperty("control").GetProperty("port").GetInt32());
        Assert.Equal(JsonValueKind.Null, source.GetProperty("control").GetProperty("credentials").ValueKind);
    }

    /// <summary>
    /// A source whose kind is not registered is not read
    /// </summary>
    [Fact]
    public void ASourceThatIsNotRegisteredIsRefused()
    {
        string json = Document("\"kind\":\"upnp\",\"host\":\"x\",\"transport\":{\"kind\":\"slimproto\",\"port\":3483},\"control\":null");

        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize(json, s_json));
    }

    /// <summary>
    /// A transport whose kind is not registered is not read
    /// </summary>
    [Fact]
    public void ATransportThatIsNotRegisteredIsRefused()
    {
        string json = Document("\"kind\":\"lms\",\"host\":\"x\",\"transport\":{\"kind\":\"upnp\",\"port\":3483},\"control\":null");

        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize(json, s_json));
    }

    /// <summary>
    /// A source with a member its settings do not have is not read
    /// </summary>
    [Fact]
    public void AnUnknownMemberIsRefused()
    {
        string json = Document("\"kind\":\"roon\",\"host\":\"x\",\"transport\":{\"kind\":\"slimproto\",\"port\":3483},\"control\":null,\"zone\":1");

        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize(json, s_json));
    }

    /// <summary>
    /// A source without a member of its settings is not read
    /// </summary>
    [Fact]
    public void AMissingMemberIsRefused()
    {
        string json = Document("\"kind\":\"roon\",\"transport\":{\"kind\":\"slimproto\",\"port\":3483},\"control\":null");

        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize(json, s_json));
    }

    /// <summary>
    /// A transport without a member of its settings is not read
    /// </summary>
    [Fact]
    public void AMissingMemberOfTheTransportIsRefused()
    {
        string json = Document("\"kind\":\"lms\",\"host\":\"x\",\"transport\":{\"kind\":\"slimproto\"},\"control\":null");

        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize(json, s_json));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The providers of the server, which the JSON only asks for their kinds and their settings types
    /// </summary>
    /// <returns>The providers</returns>
    private static ISourceProvider[] Providers()
    {
        SlimProtoTransport slimProto = new SlimProtoTransport(NullLogger.Instance);

        return
        [
            new LmsSourceProvider(slimProto, new LmsRadioSourceStore(new Database(":memory:")), NullLogger.Instance),
            new RoonSourceProvider(slimProto, new RoonDeviceRecordStore(new Database(":memory:")), NullLogger.Instance),
        ];
    }

    /// <summary>
    /// Runtime settings with <paramref name="source"/>
    /// </summary>
    /// <param name="source">The source</param>
    /// <returns>The settings</returns>
    private static RuntimeSettings Settings(SourceSettings source) =>
        new RuntimeSettings(7, source, 4, new EngineSettings { MultiThreaded = false, Backend = new CpuBackend() });

    /// <summary>
    /// A stored document whose source has the members <paramref name="source"/>
    /// </summary>
    /// <param name="source">The members of the source</param>
    /// <returns>The JSON of the document</returns>
    private static string Document(string source) =>
        $"{{\"revision\":1,\"source\":{{{source}}},\"max_pipelines\":4,\"engine\":{{\"multi_threaded\":false,\"backend\":{{\"kind\":\"cpu\"}}}}}}";

    #endregion
}
