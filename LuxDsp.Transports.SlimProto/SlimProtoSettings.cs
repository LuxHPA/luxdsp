using System.Text.Json.Serialization;
using LuxDsp.Sources;

namespace LuxDsp.Transports.SlimProto;

/// <summary>
/// The SlimProto transport of a source, as the settings store it
/// </summary>
/// <param name="Port">The SlimProto port of the server, 3483 on a default server</param>
public sealed record SlimProtoSettings(ushort Port) : TransportSettings
{
    /// <inheritdoc/>
    [JsonIgnore]
    public override string Kind => SlimProtoTransport.Kind.Kind;
}

/// <summary>
/// What a source tells SlimProto about its server
/// </summary>
/// <param name="Host">The host of the server, a name or an IPv4 address</param>
/// <param name="Port">The SlimProto port of the server</param>
/// <param name="VolumeCurve">The volume curve of the server, which gives the volume of each gain it sets</param>
public sealed record SlimProtoServer(string Host, ushort Port, VolumeCurve VolumeCurve);
