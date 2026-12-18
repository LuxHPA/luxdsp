// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Sources.Lms.Cometd;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Sources.Lms.Json;

/// <summary>
/// The JSON of LMS. Its encoder writes a scalar as a number or as a string depending on how the value was last used,
/// so numbers are also read from strings, text also from numbers and flags from either.
/// </summary>
[JsonSourceGenerationOptions(
    NumberHandling = JsonNumberHandling.AllowReadingFromString,
    Converters = new Type[] { typeof(LmsTextConverter), typeof(LmsFlagConverter) })]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(LmsServerStatus))]
[JsonSerializable(typeof(LmsPlayerStatus))]
[JsonSerializable(typeof(LmsMenuLevel))]
[JsonSerializable(typeof(LmsCatalogList))]
[JsonSerializable(typeof(LmsArtistList))]
[JsonSerializable(typeof(LmsAlbumList))]
[JsonSerializable(typeof(LmsTrackList))]
[JsonSerializable(typeof(LmsGenreList))]
[JsonSerializable(typeof(LmsIndexList))]
[JsonSerializable(typeof(LmsSavedPlaylistList))]
[JsonSerializable(typeof(LmsPlaylistTrackList))]
[JsonSerializable(typeof(LmsPlaylistNaming))]
[JsonSerializable(typeof(LmsFavoriteMatch))]
[JsonSerializable(typeof(LmsCountResult))]
[JsonSerializable(typeof(LmsSavedQueue))]
[JsonSerializable(typeof(LmsPreferenceValue))]
[JsonSerializable(typeof(IReadOnlyList<CometdMessage>))]
internal sealed partial class LmsJsonContext : JsonSerializerContext;
