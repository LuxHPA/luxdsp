using LuxDsp.Engine.Conversion;
using LuxDsp.Engine.Impulses;
using LuxDsp.Engine.Profiles;
using LuxHPA.Common;
using LuxHPA.Common.Converters;
using LuxHPA.Protocol.Json;
using LuxHPA.Protocol.Messages;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace LuxDsp.Engine;

/// <summary>
/// JSON of the documents the engine stores and hashes, with the conventions of the API
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowOutOfOrderMetadataProperties = true,
    AllowDuplicateProperties = false,
    Converters = [typeof(ShortestDoubleConverter)])]
[JsonSerializable(typeof(IReadOnlyList<ChannelRole>))]
[JsonSerializable(typeof(ProfileDocument))]
[JsonSerializable(typeof(EqElement))]
[JsonSerializable(typeof(FirElement))]
[JsonSerializable(typeof(GainElement))]
[JsonSerializable(typeof(DelayElement))]
[JsonSerializable(typeof(CrossfeedElement))]
[JsonSerializable(typeof(FirfitElement))]
[JsonSerializable(typeof(BiquadElement))]
[JsonSerializable(typeof(Scope))]
[JsonSerializable(typeof(Scope.Element), TypeInfoPropertyName = "ScopeElement")]
[JsonSerializable(typeof(Grid))]
[JsonSerializable(typeof(Analysis))]
[JsonSerializable(typeof(PlayerConversion))]
[JsonSerializable(typeof(Mode.Automatic), TypeInfoPropertyName = "ModeAutomatic")]
[JsonSerializable(typeof(Mode.Opus), TypeInfoPropertyName = "ModeOpus")]
[JsonSerializable(typeof(Depth.Automatic), TypeInfoPropertyName = "DepthAutomatic")]
[JsonSerializable(typeof(Depth.Fixed), TypeInfoPropertyName = "DepthFixed")]
[JsonSerializable(typeof(PcmRate.Source), TypeInfoPropertyName = "PcmRateSource")]
[JsonSerializable(typeof(PcmRate.DacMaximum), TypeInfoPropertyName = "PcmRateDacMaximum")]
[JsonSerializable(typeof(PcmRate.Fixed), TypeInfoPropertyName = "PcmRateFixed")]
[JsonSerializable(typeof(DsdRate.Source), TypeInfoPropertyName = "DsdRateSource")]
[JsonSerializable(typeof(DsdRate.DacMaximum), TypeInfoPropertyName = "DsdRateDacMaximum")]
[JsonSerializable(typeof(DsdRate.Fixed), TypeInfoPropertyName = "DsdRateFixed")]
[JsonSerializable(typeof(Section))]
[JsonSerializable(typeof(ConversionOptions))]
[JsonSerializable(typeof(List<Issue>))]
[JsonSerializable(typeof(Element))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(double?))]
[JsonSerializable(typeof(VolumeControl))]
[JsonSerializable(typeof(DeviceAccess?))]
internal sealed partial class EngineJsonContext : JsonSerializerContext
{
    /// <summary>
    /// The context with the relaxed encoder: text outside ASCII is written as it is
    /// </summary>
    public static EngineJsonContext Relaxed =>
        field ??= new EngineJsonContext(Support.RelaxedJsonOptions(Default.Options));

    /// <summary>
    /// The options of <see cref="Relaxed"/> that write the protocol records as on the wire, ahead of this context
    /// </summary>
    public static JsonSerializerOptions Wire
    {
        get
        {
            if (field is null)
            {
                JsonSerializerOptions options = Support.RelaxedJsonOptions(Default.Options);
                options.TypeInfoResolver = JsonTypeInfoResolver.Combine(ProtocolJson.TypeInfoResolver, Default);
                field = options;
            }
            return field;
        }
    }
}
