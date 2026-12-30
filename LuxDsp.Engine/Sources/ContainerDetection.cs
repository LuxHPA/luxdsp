// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers;
using System.Numerics;

namespace LuxDsp.Engine.Sources;

/// <summary>
/// An audio container the server recognizes
/// </summary>
internal enum Container
{
    /// <summary>
    /// RIFF WAVE
    /// </summary>
    Wav,

    /// <summary>
    /// AIFF and AIFF-C
    /// </summary>
    Aiff,

    /// <summary>
    /// Native FLAC
    /// </summary>
    Flac,

    /// <summary>
    /// ALAC or AAC in an MP4 container
    /// </summary>
    Mp4,

    /// <summary>
    /// MPEG audio layers I to III
    /// </summary>
    Mp3,

    /// <summary>
    /// AAC with ADTS framing
    /// </summary>
    Aac,

    /// <summary>
    /// Vorbis in Ogg
    /// </summary>
    Vorbis,

    /// <summary>
    /// Opus in Ogg
    /// </summary>
    Opus,

    /// <summary>
    /// FLAC in Ogg
    /// </summary>
    OggFlac,

    /// <summary>
    /// WavPack
    /// </summary>
    WavPack,

    /// <summary>
    /// Monkey's Audio
    /// </summary>
    Ape,

    /// <summary>
    /// Musepack, stream version 7 or 8
    /// </summary>
    Musepack,

    /// <summary>
    /// DSD stream file
    /// </summary>
    Dsf,

    /// <summary>
    /// DSDIFF
    /// </summary>
    Dff,
}

/// <summary>
/// Recognizes the audio container from the first bytes of a source, whatever the music server declared
/// </summary>
internal static class ContainerDetection
{
    #region Constants

    /// <summary>
    /// Bytes scanned for a frame header when the stream starts inside a frame or without its header
    /// </summary>
    private const int FrameScan = 8 * 1024;

    /// <summary>
    /// Bytes read from the source at a time while detecting
    /// </summary>
    private const int ChunkBytes = 4096;

    #endregion

    #region Static fields

    /// <summary>
    /// Codecs of the MP4 container, returned without copying
    /// </summary>
    private static readonly string[] s_mp4Codecs = ["alac", "aac"];

    /// <summary>
    /// Codecs of the MP3 container, returned without copying
    /// </summary>
    private static readonly string[] s_mp3Codecs = ["mp3"];

    /// <summary>
    /// Codecs of the Vorbis container, returned without copying
    /// </summary>
    private static readonly string[] s_vorbisCodecs = ["vorbis"];

    /// <summary>
    /// Codecs of the Opus container, returned without copying
    /// </summary>
    private static readonly string[] s_opusCodecs = ["opus"];

    /// <summary>
    /// Codecs of the Ogg FLAC container, returned without copying
    /// </summary>
    private static readonly string[] s_oggFlacCodecs = ["flac"];

    /// <summary>
    /// Codecs of the Monkey's Audio container, returned without copying
    /// </summary>
    private static readonly string[] s_apeCodecs = ["ape"];

    /// <summary>
    /// Codecs of the Musepack container, returned without copying
    /// </summary>
    private static readonly string[] s_musepackCodecs = ["mpc7", "mpc8"];

    #endregion

    #region Public methods

    /// <summary>
    /// Name shown in the signal path
    /// </summary>
    /// <param name="container">The container</param>
    /// <returns>Its name</returns>
    public static string Label(this Container container) => container switch
    {
        Container.Wav => "wav",
        Container.Aiff => "aiff",
        Container.Flac => "flac",
        Container.Mp4 => "mp4",
        Container.Mp3 => "mp3",
        Container.Aac => "aac",
        Container.Vorbis => "vorbis",
        Container.Opus => "opus",
        Container.OggFlac => "flac",
        Container.WavPack => "wavpack",
        Container.Ape => "ape",
        Container.Musepack => "musepack",
        Container.Dsf => "dsf",
        _ => "dff",
    };

    /// <summary>
    /// SoX file type that decodes this container; SoX reads the codec from the file
    /// </summary>
    /// <param name="container">The container</param>
    /// <returns>The SoX file type</returns>
    public static string SoxType(this Container container) => container switch
    {
        Container.Wav => "wav",
        Container.Aiff => "aiff",
        Container.Flac => "flac",
        Container.Mp4 => "m4a",
        Container.Mp3 => "mp3",
        Container.Aac => "aac",
        Container.Vorbis => "ogg",
        Container.Opus => "ogg",
        Container.OggFlac => "ogg",
        Container.WavPack => "wv",
        Container.Ape => "ape",
        Container.Musepack => "mpc",
        Container.Dsf => "dsf",
        _ => "dff",
    };

    /// <summary>
    /// Codecs SoX needs in its codec list to decode this container; the formats that decode by themselves need none.
    /// MP4 is ALAC or AAC, which SoX builds together, as it does the two Musepack stream versions.
    /// </summary>
    /// <param name="container">The container</param>
    /// <returns>The codec names</returns>
    public static IReadOnlyList<string> SoxCodecs(this Container container) => container switch
    {
        Container.Mp4 => s_mp4Codecs,
        Container.Mp3 => s_mp3Codecs,
        Container.Vorbis => s_vorbisCodecs,
        Container.Opus => s_opusCodecs,
        Container.OggFlac => s_oggFlacCodecs,
        Container.Ape => s_apeCodecs,
        Container.Musepack => s_musepackCodecs,
        _ => [],
    };

    /// <summary>
    /// Whether the container holds DSD
    /// </summary>
    /// <param name="container">The container</param>
    /// <returns>Whether it is DSF or DFF</returns>
    public static bool IsDsd(this Container container) => container == Container.Dsf || container == Container.Dff;

    /// <summary>
    /// Names the container and puts the examined bytes back; leading ID3v2 tags are discarded. When the source may be
    /// raw PCM, only container signatures count: PCM samples can look like an MPEG frame header.
    /// </summary>
    /// <param name="source">The source, at the start of its body</param>
    /// <param name="rawPcmPossible">The source may be raw PCM</param>
    /// <returns>The container; <see langword="null"/> when it is not recognized or the source ends inside a tag</returns>
    public static async ValueTask<Container?> DetectAsync(TrackSource source, bool rawPcmPossible)
    {
        byte[] chunk = ArrayPool<byte>.Shared.Rent(ChunkBytes);
        byte[] prefix = ArrayPool<byte>.Shared.Rent(FrameScan + ChunkBytes);
        int length = 0;
        bool ended = false;
        try
        {
            Container? verdict;
            while (true)
            {
                int? tag = Id3Length(prefix.AsSpan(0, length));
                if (tag.HasValue)
                {
                    if (length >= tag.Value)
                    {
                        prefix.AsSpan(tag.Value, length - tag.Value).CopyTo(prefix);
                        length -= tag.Value;
                        continue;
                    }

                    // The rest of the tag is read and dropped
                    if (!await DropAsync(source, chunk, tag.Value - length))
                        return null;

                    length = 0;
                    continue;
                }

                Verdict classified = Classify(prefix.AsSpan(0, length), rawPcmPossible, ended);
                if (classified.Outcome == Outcome.Known)
                {
                    verdict = classified.Container;
                    break;
                }

                if (classified.Outcome == Outcome.Unknown || ended)
                {
                    verdict = null;
                    break;
                }

                int count = await source.ReadAsync(chunk.AsMemory(0, ChunkBytes));
                ended = count == 0;
                if (length + count > prefix.Length)
                {
                    byte[] grown = ArrayPool<byte>.Shared.Rent(Math.Max(prefix.Length * 2, length + count));
                    prefix.AsSpan(0, length).CopyTo(grown);
                    ArrayPool<byte>.Shared.Return(prefix);
                    prefix = grown;
                }

                chunk.AsSpan(0, count).CopyTo(prefix.AsSpan(length));
                length += count;
            }

            source.Unread(prefix.AsSpan(0, length));
            return verdict;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
            ArrayPool<byte>.Shared.Return(prefix);
        }
    }

    /// <summary>
    /// Bits per sample a native FLAC stream declares in its STREAMINFO block, which follows the <c>fLaC</c> marker;
    /// the bytes read go back to the source
    /// </summary>
    /// <param name="source">The source, at the start of its body</param>
    /// <returns>The bits per sample, or <see langword="null"/> when the stream does not start with STREAMINFO</returns>
    public static async ValueTask<ushort?> FlacBitsAsync(TrackSource source)
    {
        // Marker, block header, then STREAMINFO up to its sample size field
        const int head = 22;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(head);
        try
        {
            int length = 0;
            while (length < head)
            {
                int count = await source.ReadAsync(buffer.AsMemory(length, head - length));
                if (count == 0)
                    break;

                length += count;
            }

            source.Unread(buffer.AsSpan(0, length));

            // STREAMINFO is block type 0; its bits per sample minus one are the 5 bits after the 20-bit rate and the
            // 3-bit channel count
            if (length < head || !buffer.AsSpan(0, 4).SequenceEqual("fLaC"u8) || (buffer[4] & 0x7f) != 0)
                return null;

            return (ushort)((((buffer[20] & 1) << 4) | (buffer[21] >> 4)) + 1);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Reads and drops <paramref name="remaining"/> bytes of <paramref name="source"/>
    /// </summary>
    /// <param name="source">The source</param>
    /// <param name="chunk">The buffer of the reads</param>
    /// <param name="remaining">The bytes to drop</param>
    /// <returns>Whether they were all there before the end of the source</returns>
    private static async ValueTask<bool> DropAsync(TrackSource source, byte[] chunk, int remaining)
    {
        while (remaining > 0)
        {
            int skipped = await source.ReadAsync(chunk.AsMemory(0, Math.Min(remaining, ChunkBytes)));
            if (skipped == 0)
                return false;

            remaining -= skipped;
        }

        return true;
    }

    /// <summary>
    /// Total size of a complete ID3v2 tag header at the start of <paramref name="bytes"/>
    /// </summary>
    /// <param name="bytes">The bytes read so far</param>
    /// <returns>The size of the tag, or <see langword="null"/> when no complete tag header starts there</returns>
    private static int? Id3Length(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 10 || !bytes.Slice(0, 3).SequenceEqual("ID3"u8))
            return null;

        int size = 0;
        foreach (byte value in bytes.Slice(6, 4))
        {
            if ((value & 0x80) != 0)
                return null;

            size = (size << 7) | value;
        }

        int footer = (bytes[5] & 0x10) != 0 ? 10 : 0;
        return 10 + size + footer;
    }

    /// <summary>
    /// The container a signature at the start names or, when the source cannot be raw PCM, the first frame header found
    /// within <see cref="FrameScan"/> bytes
    /// </summary>
    /// <param name="bytes">The bytes read so far</param>
    /// <param name="rawPcmPossible">The source may be raw PCM</param>
    /// <param name="ended">The source has ended</param>
    /// <returns>The outcome, with the container when it is known</returns>
    private static Verdict Classify(ReadOnlySpan<byte> bytes, bool rawPcmPossible, bool ended)
    {
        if (bytes.Length < 12)
            return new Verdict(Outcome.NeedMore, default);

        ReadOnlySpan<byte> magic = bytes.Slice(0, 4);
        ReadOnlySpan<byte> second = bytes.Slice(4, 4);
        ReadOnlySpan<byte> third = bytes.Slice(8, 4);
        if (magic.SequenceEqual("RIFF"u8) && third.SequenceEqual("WAVE"u8))
            return new Verdict(Outcome.Known, Container.Wav);

        if (magic.SequenceEqual("FORM"u8) && (third.SequenceEqual("AIFF"u8) || third.SequenceEqual("AIFC"u8)))
            return new Verdict(Outcome.Known, Container.Aiff);

        if (second.SequenceEqual("ftyp"u8))
            return new Verdict(Outcome.Known, Container.Mp4);

        if (magic.SequenceEqual("fLaC"u8))
            return new Verdict(Outcome.Known, Container.Flac);

        if (magic.SequenceEqual("wvpk"u8))
            return new Verdict(Outcome.Known, Container.WavPack);

        if (magic.SequenceEqual("MAC "u8))
            return new Verdict(Outcome.Known, Container.Ape);

        if (magic.SequenceEqual("MPCK"u8) || magic.StartsWith("MP+"u8))
            return new Verdict(Outcome.Known, Container.Musepack);

        if (magic.SequenceEqual("DSD "u8))
            return new Verdict(Outcome.Known, Container.Dsf);

        if (magic.SequenceEqual("FRM8"u8))
            return new Verdict(Outcome.Known, Container.Dff);

        if (magic.SequenceEqual("OggS"u8))
        {
            // The codec is named by the first packet of the first page
            if (bytes.Length <= 26 || bytes.Length < 27 + bytes[26] + 8)
                return new Verdict(Outcome.NeedMore, default);

            ReadOnlySpan<byte> packet = bytes.Slice(27 + bytes[26], 8);
            if (packet.StartsWith("\u0001vorbis"u8))
                return new Verdict(Outcome.Known, Container.Vorbis);

            // The first packet of Ogg FLAC is 0x7F, "FLAC" and its mapping version
            if (packet.StartsWith("\u007fFLAC"u8))
                return new Verdict(Outcome.Known, Container.OggFlac);

            return packet.SequenceEqual("OpusHead"u8) ? new Verdict(Outcome.Known, Container.Opus) : new Verdict(Outcome.Unknown, default);
        }

        if (rawPcmPossible)
            return new Verdict(Outcome.Unknown, default);

        for (int start = 0; start < Math.Min(bytes.Length, FrameScan); start++)
        {
            Verdict verdict = Frame(bytes.Slice(start), ended);
            if (verdict.Outcome != Outcome.Unknown)
                return verdict;
        }

        return new Verdict(bytes.Length < FrameScan ? Outcome.NeedMore : Outcome.Unknown, default);
    }

    /// <summary>
    /// The frame that starts in <paramref name="bytes"/>. A FLAC frame without the stream header, as the music server
    /// sends it after a seek, has the same <c>FF F8</c>/<c>FF F9</c> sync as MPEG-2 ADTS: there each one counts only
    /// with its own proof, the header CRC-8 for FLAC and the next frame for ADTS; once the stream has ended, a missing
    /// proof counts as absent.
    /// </summary>
    /// <param name="bytes">The bytes from a candidate frame start on</param>
    /// <param name="ended">The source has ended</param>
    /// <returns>The outcome, with the container when it is known</returns>
    private static Verdict Frame(ReadOnlySpan<byte> bytes, bool ended)
    {
        if (bytes.Length < 4)
            return new Verdict(Outcome.NeedMore, default);

        if (bytes[0] != 0xff || (bytes[1] & 0xfe) != 0xf8)
        {
            // An MPEG audio frame header: layer bits 00 mean ADTS, the others MPEG layers I-III
            if (bytes[0] != 0xff || (bytes[1] & 0xe0) != 0xe0)
                return new Verdict(Outcome.Unknown, default);

            if ((bytes[1] & 0xf6) == 0xf0)
                return ((bytes[2] >> 2) & 0x0f) < 13 ? new Verdict(Outcome.Known, Container.Aac) : new Verdict(Outcome.Unknown, default);

            int version = (bytes[1] >> 3) & 0x03;
            int layer = (bytes[1] >> 1) & 0x03;
            int bitrate = bytes[2] >> 4;
            int frequency = (bytes[2] >> 2) & 0x03;
            return version != 1 && layer != 0 && bitrate != 0 && bitrate != 0x0f && frequency != 3
                ? new Verdict(Outcome.Known, Container.Mp3)
                : new Verdict(Outcome.Unknown, default);
        }

        bool? flac = FlacFrame(bytes) ?? (ended ? false : null);
        bool? adts = AdtsFrames(bytes) ?? (ended ? false : null);
        if (flac == true && adts == false)
            return new Verdict(Outcome.Known, Container.Flac);

        if (flac == false && adts == true)
            return new Verdict(Outcome.Known, Container.Aac);

        if (flac is null || adts is null)
            return new Verdict(Outcome.NeedMore, default);

        return new Verdict(Outcome.Unknown, default);
    }

    /// <summary>
    /// A FLAC frame header (RFC 9639, 9.1) with the right CRC-8
    /// </summary>
    /// <param name="bytes">The bytes from the frame sync on</param>
    /// <returns>Whether the header is valid; <see langword="null"/> while it is incomplete</returns>
    private static bool? FlacFrame(ReadOnlySpan<byte> bytes)
    {
        int block = bytes[2] >> 4;
        int rate = bytes[2] & 0x0f;
        int channels = bytes[3] >> 4;
        int depth = (bytes[3] >> 1) & 0x07;
        if (block == 0 || rate == 0x0f || channels > 10 || depth == 3 || (bytes[3] & 0x01) != 0)
            return false;

        if (bytes.Length < 5)
            return null;

        // Frame or sample number in UTF-8 coding: 6 bytes at most, 7 with variable blocks
        int ones = BitOperations.LeadingZeroCount((uint)(byte)~bytes[4]) - 24;
        int extra;
        if (ones == 0)
        {
            extra = 0;
        }
        else if (ones >= 2 && ones <= 7)
        {
            extra = ones - 1;
        }
        else
        {
            return false;
        }

        if (extra > 5 && bytes[1] == 0xf8)
            return false;

        if (bytes.Length < 5 + extra)
            return null;

        foreach (byte value in bytes.Slice(5, extra))
        {
            if ((value & 0xc0) != 0x80)
                return false;
        }

        int blockBytes = block switch
        {
            6 => 1,
            7 => 2,
            _ => 0,
        };
        int rateBytes = rate switch
        {
            12 => 1,
            13 => 2,
            14 => 2,
            _ => 0,
        };
        int length = 5 + extra + blockBytes + rateBytes;
        if (bytes.Length <= length)
            return null;

        // CRC-8 of the header: polynomial x^8 + x^2 + x + 1, initial value 0
        byte crc = 0;
        foreach (byte value in bytes.Slice(0, length))
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 0x80) != 0 ? (byte)((crc << 1) ^ 0x07) : (byte)(crc << 1);
        }

        return crc == bytes[length];
    }

    /// <summary>
    /// An ADTS header followed, where the frame ends, by one with the same fixed header
    /// </summary>
    /// <param name="bytes">The bytes from the frame sync on</param>
    /// <returns>Whether both headers are there; <see langword="null"/> until the next one has arrived</returns>
    private static bool? AdtsFrames(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 7)
            return null;

        int length = ((bytes[3] & 0x03) << 11) | (bytes[4] << 3) | (bytes[5] >> 5);
        if (((bytes[2] >> 2) & 0x0f) >= 13 || length < 7)
            return false;

        if (bytes.Length < length + 4)
            return null;

        ReadOnlySpan<byte> next = bytes.Slice(length, 4);
        return next[0] == 0xff && next[1] == bytes[1] && next[2] == bytes[2] && (next[3] & 0xf0) == (bytes[3] & 0xf0);
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// What examining the bytes read so far concluded
    /// </summary>
    /// <param name="Outcome">The outcome</param>
    /// <param name="Container">The container, when <paramref name="Outcome"/> is <see cref="Outcome.Known"/></param>
    private readonly record struct Verdict(Outcome Outcome, Container Container);

    /// <summary>
    /// Outcome of examining the bytes read so far
    /// </summary>
    private enum Outcome
    {
        /// <summary>
        /// The bytes name a container
        /// </summary>
        Known,

        /// <summary>
        /// The bytes name no container the server recognizes
        /// </summary>
        Unknown,

        /// <summary>
        /// More bytes are needed to decide
        /// </summary>
        NeedMore,
    }

    #endregion
}
