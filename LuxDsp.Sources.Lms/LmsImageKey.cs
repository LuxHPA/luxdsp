// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace LuxDsp.Sources.Lms;

/// <summary>
/// The keys of the images of LMS: the cover id of a track or album, or the address of an image, wrapped so that the
/// key travels in a path and the image is always read from the web server of LMS
/// </summary>
internal static class LmsImageKey
{
    #region Constants

    /// <summary>
    /// The prefix of a cover id
    /// </summary>
    private const string Cover = "c:";

    /// <summary>
    /// The prefix of an address, absolute or on the web server of LMS
    /// </summary>
    private const string Address = "u:";

    #endregion

    #region Public methods

    /// <summary>
    /// The key of the cover of <paramref name="track"/>, when it has one
    /// </summary>
    /// <param name="track">The track</param>
    /// <returns>The key, or <see langword="null"/> for a track without cover</returns>
    public static string? Of(LmsTrack track)
    {
        if (!string.IsNullOrEmpty(track.CoverId))
            return Encode(Cover + track.CoverId);
        if (!string.IsNullOrEmpty(track.ArtworkUrl))
            return Encode(Address + track.ArtworkUrl);
        return null;
    }

    /// <summary>
    /// The key of the cover of <paramref name="album"/>, when it has one
    /// </summary>
    /// <param name="album">The album</param>
    /// <returns>The key, or <see langword="null"/> for an album without cover</returns>
    public static string? Of(LmsAlbum album)
    {
        if (!string.IsNullOrEmpty(album.ArtworkTrackId))
            return Encode(Cover + album.ArtworkTrackId);
        if (!string.IsNullOrEmpty(album.ArtworkUrl))
            return Encode(Address + album.ArtworkUrl);
        return null;
    }

    /// <summary>
    /// The key of the image of <paramref name="item"/>, when it is artwork of its content: a cover of the library or an
    /// image of a service, not an icon of the skin of LMS or of a plugin, under <c>html/</c> or <c>plugins/</c>
    /// </summary>
    /// <param name="item">The item of a menu</param>
    /// <returns>The key, or <see langword="null"/> for an item without artwork</returns>
    public static string? Of(LmsMenuItem item)
    {
        if (string.IsNullOrEmpty(item.Image))
            return null;

        string path = item.Image.TrimStart('/');
        if (path.StartsWith("html/", StringComparison.Ordinal) || path.StartsWith("plugins/", StringComparison.Ordinal))
            return null;

        return Encode(Address + item.Image);
    }

    /// <summary>
    /// The path on the web server of LMS of the image of <paramref name="key"/> scaled to
    /// <paramref name="pixels"/> square: <c>/music/&lt;cover&gt;/cover_&lt;W&gt;x&lt;H&gt;.jpg</c> for a cover,
    /// <c>/imageproxy/&lt;address&gt;/image_&lt;W&gt;x&lt;H&gt;.jpg</c> for an http or https address, the path with
    /// the size before its extension for any other address, an image of LMS itself
    /// </summary>
    /// <param name="key">The key of the image</param>
    /// <param name="pixels">The side of the image</param>
    /// <returns>The path, or <see langword="null"/> when the key is not one of these</returns>
    public static string? ServerPath(string key, int pixels)
    {
        string text;
        try
        {
            text = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(key));
        }
        catch (FormatException)
        {
            return null;
        }

        string size = string.Create(CultureInfo.InvariantCulture, $"{pixels}x{pixels}");
        if (text.StartsWith(Cover, StringComparison.Ordinal))
        {
            // LMS gives the tracks of its library a hexadecimal cover id and remote tracks their negative id
            string cover = text.Substring(Cover.Length);
            string digits = cover.StartsWith('-') ? cover.Substring(1) : cover;
            return digits.Length > 0 && digits.All(char.IsAsciiLetterOrDigit) ? $"/music/{cover}/cover_{size}.jpg" : null;
        }
        if (!text.StartsWith(Address, StringComparison.Ordinal))
            return null;

        string address = text.Substring(Address.Length);
        if (Uri.TryCreate(address, UriKind.Absolute, out Uri? absolute) && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
            return $"/imageproxy/{Uri.EscapeDataString(address)}/image_{size}.jpg";

        string path = address.Split('?')[0].TrimStart('/');
        if (path.Length == 0 || path.Split('/').Any(segment => segment.Length == 0 || segment == "." || segment == ".."))
            return null;

        string extension = Path.GetExtension(path);
        return $"/{path.Substring(0, path.Length - extension.Length)}_{size}{extension}";
    }

    #endregion

    #region Private methods

    /// <summary>
    /// <paramref name="text"/> in base64url
    /// </summary>
    /// <param name="text">The key before encoding</param>
    /// <returns>The key</returns>
    private static string Encode(string text)
    {
        return Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));
    }

    #endregion
}
