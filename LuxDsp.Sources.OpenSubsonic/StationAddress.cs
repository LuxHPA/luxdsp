// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.OpenSubsonic;

/// <summary>
/// The address an internet station sends its audio from. Many stations give the address of a playlist, <c>.m3u</c>,
/// <c>.m3u8</c> or <c>.pls</c>, that holds it.
/// </summary>
internal static class StationAddress
{
    #region Public methods

    /// <summary>
    /// Creates the request of the audio of a station, reading its playlist where it has one
    /// </summary>
    /// <param name="http">The client the playlist is read through</param>
    /// <param name="station">The address of the station</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The request</returns>
    /// <exception cref="HttpRequestException">The server of the playlist is away or refused it</exception>
    /// <exception cref="InvalidDataException">The playlist has no address to play</exception>
    public static async Task<HttpRequestMessage> RequestAsync(
        HttpClient http, Uri station, CancellationToken cancellationToken)
    {
        string type = Path.GetExtension(station.AbsolutePath).ToLowerInvariant();
        if (type is not (".m3u" or ".m3u8" or ".pls"))
            return new HttpRequestMessage(HttpMethod.Get, station);

        using HttpResponseMessage response = await GetPlaylistAsync(http, station, cancellationToken);
        response.EnsureSuccessStatusCode();
        string[] lines = (await response.Content.ReadAsStringAsync(cancellationToken)).Split(
            '\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // The playlist of an HLS stream lists pieces of audio, not the address of a stream
        if (lines.Any(line => line.StartsWith("#EXT-X", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"{station} is an HLS stream");

        const string firstFile = "File1=";
        string? entry = type == ".pls"
            ? lines.FirstOrDefault(line => line.StartsWith(firstFile, StringComparison.OrdinalIgnoreCase))
                ?[firstFile.Length..]
            : lines.FirstOrDefault(line => !line.StartsWith('#'));
        // The address may be relative to that of the playlist, after its redirects
        return Uri.TryCreate(response.RequestMessage!.RequestUri, entry, out Uri? audio) && ServerHttp.IsHttp(audio)
            ? new HttpRequestMessage(HttpMethod.Get, audio)
            : throw new InvalidDataException($"{station} has no HTTP address to play");
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Reads the playlist of a station
    /// </summary>
    /// <param name="http">The client</param>
    /// <param name="station">The address of the station</param>
    /// <param name="cancellationToken">Stops the reading</param>
    /// <returns>The answer, read whole</returns>
    /// <exception cref="InvalidDataException">The answer is larger than the client takes</exception>
    private static async Task<HttpResponseMessage> GetPlaylistAsync(
        HttpClient http, Uri station, CancellationToken cancellationToken)
    {
        try
        {
            return await http.GetAsync(station, cancellationToken);
        }
        catch (HttpRequestException error)
        {
            if (error.HttpRequestError != HttpRequestError.ConfigurationLimitExceeded)
                throw;

            throw new InvalidDataException($"{station} is too large for a playlist", error);
        }
    }

    #endregion
}
