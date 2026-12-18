// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms.Cometd;

/// <summary>
/// A Bayeux message of the Cometd interface of LMS
/// </summary>
internal sealed record CometdMessage
{
    /// <summary>
    /// The channel of the message
    /// </summary>
    [JsonPropertyName("channel")]
    public string? Channel { get; init; }

    /// <summary>
    /// The id of the message, which the answer to a request repeats
    /// </summary>
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    /// <summary>
    /// The client id the server gave at the handshake
    /// </summary>
    [JsonPropertyName("clientId")]
    public string? ClientId { get; init; }

    /// <summary>
    /// Whether the request the message answers succeeded
    /// </summary>
    [JsonPropertyName("successful")]
    public bool? Successful { get; init; }

    /// <summary>
    /// Why the request failed
    /// </summary>
    [JsonPropertyName("error")]
    public string? Error { get; init; }

    /// <summary>
    /// How the client goes on
    /// </summary>
    [JsonPropertyName("advice")]
    public CometdAdvice? Advice { get; init; }

    /// <summary>
    /// The content of a message of a subscription
    /// </summary>
    [JsonPropertyName("data")]
    public JsonElement? Data { get; init; }
}
