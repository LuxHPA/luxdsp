using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms.Cometd;

/// <summary>
/// The <c>advice</c> of a Bayeux message: how the client goes on
/// </summary>
internal sealed record CometdAdvice
{
    /// <summary>
    /// <c>retry</c>, <c>handshake</c> or <c>none</c>
    /// </summary>
    [JsonPropertyName("reconnect")]
    public string? Reconnect { get; init; }
}
