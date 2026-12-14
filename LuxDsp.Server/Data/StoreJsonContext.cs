using LuxDsp.Engine;
using LuxDsp.Server.Security;
using LuxHPA.Common.Converters;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Server.Data;

/// <summary>
/// The JSON of the stored documents: <c>snake_case</c>, unknown members and duplicate members rejected, every member
/// without a default required
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowOutOfOrderMetadataProperties = true,
    AllowDuplicateProperties = false,
    Converters =
    [
        typeof(SnakeCaseEnumConverter<VulkanProfile>),
        typeof(SnakeCaseEnumConverter<SessionKind>),
    ])]
[JsonSerializable(typeof(SessionStore))]
[JsonSerializable(typeof(LuxHPA.Api.ServerLogLevel))]
public sealed partial class StoreJsonContext : JsonSerializerContext
{
    /// <summary>
    /// The context with the relaxed encoder: text outside ASCII is written as it is
    /// </summary>
    public static StoreJsonContext Relaxed =>
        field ??= new StoreJsonContext(new JsonSerializerOptions(Default.Options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}
