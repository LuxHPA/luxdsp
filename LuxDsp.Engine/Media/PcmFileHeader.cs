// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Buffers.Binary;

namespace LuxDsp.Engine.Media;

/// <summary>
/// The header of a WAV or AIFF file up to its samples
/// </summary>
internal sealed class PcmFileHeader
{
    #region Constants

    /// <summary>
    /// Largest format chunk accepted
    /// </summary>
    private const ulong FormatLimit = 64 * 1024;

    /// <summary>
    /// The length a stream of unknown length declares, and the 32-bit length of an RF64 chunk whose length is in the
    /// <c>ds64</c> chunk
    /// </summary>
    private const uint Unknown = uint.MaxValue;

    /// <summary>
    /// The smallest of the lengths that stand for an unknown one: SoX writes this, rounded down to whole
    /// sample frames, LAME <c>7FFFFFFF</c>
    /// </summary>
    private const uint UnknownSox = 0x7fff_f000;

    #endregion

    #region Fields

    /// <summary>
    /// The form of an AIFF file, <c>AIFF</c> or <c>AIFC</c>; empty for WAV
    /// </summary>
    private readonly byte[] _form;

    /// <summary>
    /// The format chunk as the file holds it, <c>fmt </c> or <c>COMM</c>, with its padding
    /// </summary>
    private readonly byte[] _format;

    #endregion

    #region Constructor

    /// <summary>
    /// The header with this format chunk
    /// </summary>
    /// <param name="form">The form of an AIFF file; empty for WAV</param>
    /// <param name="format">The format chunk with its header and its padding</param>
    /// <param name="dataBytes">The bytes of the samples; <see langword="null"/> when unknown</param>
    private PcmFileHeader(byte[] form, byte[] format, ulong? dataBytes)
    {
        this._form = form;
        this._format = format;
        this.DataBytes = dataBytes;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Reads a file from its beginning to its first sample
    /// </summary>
    /// <param name="fill">Fills a buffer from the file; returns the bytes read, fewer at the end of the file</param>
    /// <param name="skip">Goes past bytes of the file</param>
    /// <returns>
    /// The header; <see langword="null"/> when the file is not WAV or AIFF, or has no format before its samples
    /// </returns>
    public static async Task<PcmFileHeader?> ReadAsync(
        Func<Memory<byte>, ValueTask<int>> fill,
        Func<ulong, ValueTask> skip)
    {
        byte[] head = new byte[12];
        if (await fill(head) < head.Length)
            return null;

        bool aiff = head.AsSpan(0, 4).SequenceEqual("FORM"u8);
        bool rf64 = head.AsSpan(0, 4).SequenceEqual("RF64"u8);
        bool wave = (rf64 || head.AsSpan(0, 4).SequenceEqual("RIFF"u8)) && head.AsSpan(8, 4).SequenceEqual("WAVE"u8);
        if (!aiff && !wave)
            return null;

        byte[] form = aiff ? head.AsSpan(8, 4).ToArray() : [];
        uint riffBytes = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4));
        byte[]? format = null;
        ulong longBytes = Unknown;
        uint factFrames = 0;
        while (await fill(head.AsMemory(0, 8)) == 8)
        {
            Span<byte> id = head.AsSpan(0, 4);
            uint size = aiff
                ? BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(4))
                : BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4));
            ulong padded = size + ((ulong)size & 1);
            bool sizes = id.SequenceEqual("ds64"u8) && rf64 && size >= 16;
            bool fact = id.SequenceEqual("fact"u8) && !aiff && size >= 4;
            if (id.SequenceEqual(aiff ? "COMM"u8 : "fmt "u8) && format is null)
            {
                if (size < (aiff ? 18 : 16) || padded > FormatLimit)
                    return null;

                format = [.. head.AsSpan(0, 8), .. new byte[padded]];
                if (await fill(format.AsMemory(8)) < (int)padded)
                    return null;
            }
            else if (sizes || fact)
            {
                int kept = sizes ? 16 : 4;
                byte[] body = new byte[kept];
                if (await fill(body) < kept)
                    return null;

                if (sizes)
                    longBytes = BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(8));
                else
                    factFrames = BinaryPrimitives.ReadUInt32LittleEndian(body);
                await skip(padded - (ulong)kept);
            }
            else if (id.SequenceEqual(aiff ? "SSND"u8 : "data"u8))
            {
                if (format is null)
                    return null;

                if (aiff)
                {
                    // The samples start past the offset the chunk declares
                    if (await fill(head.AsMemory(0, 8)) < 8)
                        return null;

                    uint offset = BinaryPrimitives.ReadUInt32BigEndian(head);
                    await skip(offset);
                    ulong before = 8 + (ulong)offset;
                    return new PcmFileHeader(form, format, size >= before && size != Unknown ? size - before : null);
                }

                PcmFileHeader open = new PcmFileHeader(form, format, null);
                uint frameBytes = (uint)Math.Max(open.FrameBytes, 1);
                uint unknownFrames = UnknownSox / frameBytes;
                ulong bytes = rf64 && size == Unknown ? longBytes : size;
                if (bytes is not (Unknown or int.MaxValue)
                    && bytes != unknownFrames * (ulong)frameBytes
                    && (bytes != 0 || riffBytes != 0))
                    return new PcmFileHeader(form, format, bytes);

                return factFrames is 0 or >= UnknownSox || factFrames == unknownFrames
                    ? open
                    : new PcmFileHeader(form, format, factFrames * (ulong)open.FrameBytes);
            }
            else
            {
                await skip(padded);
            }
        }

        return null;
    }

    /// <summary>
    /// The header of the same file without its first <paramref name="bytes"/> bytes of samples, which are not
    /// compressed
    /// </summary>
    /// <param name="bytes">The bytes of samples left out</param>
    /// <returns>The header, up to the first sample</returns>
    public byte[] After(ulong bytes)
    {
        ulong left = this.DataBytes is ulong data ? data - bytes : Unknown;
        if (this._form.Length != 0)
        {
            byte[] sound = new byte[16];
            "SSND"u8.CopyTo(sound);
            uint size = this.DataBytes is null ? Unknown : (uint)left + 8;
            BinaryPrimitives.WriteUInt32BigEndian(sound.AsSpan(4), size);
            byte[] common = [.. this._format];
            uint frames = this.DataBytes is null ? Unknown : (uint)(left / (ulong)this.FrameBytes);
            BinaryPrimitives.WriteUInt32BigEndian(common.AsSpan(10), frames);
            return [.. "FORM"u8, 0xff, 0xff, 0xff, 0xff, .. this._form, .. common, .. sound];
        }

        byte[] sizes = new byte[36];
        "ds64"u8.CopyTo(sizes);
        BinaryPrimitives.WriteUInt32LittleEndian(sizes.AsSpan(4), 28);
        ulong riffBytes = left + (ulong)(sizes.Length + this._format.Length + 12);
        BinaryPrimitives.WriteUInt64LittleEndian(sizes.AsSpan(8), riffBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(sizes.AsSpan(16), left);
        return
        [
            .. "RF64"u8, 0xff, 0xff, 0xff, 0xff, .. "WAVE"u8,
            .. sizes, .. this._format,
            .. "data"u8, 0xff, 0xff, 0xff, 0xff,
        ];
    }

    #endregion

    #region Properties

    /// <summary>
    /// The bytes of the samples; <see langword="null"/> when the file does not tell
    /// </summary>
    public ulong? DataBytes { get; }

    /// <summary>
    /// The sample rate
    /// </summary>
    public uint Rate
    {
        get
        {
            if (this._form.Length == 0)
                return BinaryPrimitives.ReadUInt32LittleEndian(this._format.AsSpan(12));

            // An 80-bit float: the exponent with its bias, then the mantissa with its integer bit
            int exponent = (BinaryPrimitives.ReadUInt16BigEndian(this._format.AsSpan(16)) & 0x7fff) - 16383;
            ulong mantissa = BinaryPrimitives.ReadUInt64BigEndian(this._format.AsSpan(18));
            return exponent is >= 0 and < 32 ? (uint)(mantissa >> (63 - exponent)) : 0;
        }
    }

    /// <summary>
    /// The channels
    /// </summary>
    public int Channels =>
        this._form.Length == 0
            ? BinaryPrimitives.ReadUInt16LittleEndian(this._format.AsSpan(10))
            : BinaryPrimitives.ReadUInt16BigEndian(this._format.AsSpan(8));

    /// <summary>
    /// The bits per sample
    /// </summary>
    public int Bits =>
        this._form.Length == 0
            ? BinaryPrimitives.ReadUInt16LittleEndian(this._format.AsSpan(22))
            : BinaryPrimitives.ReadUInt16BigEndian(this._format.AsSpan(14));

    /// <summary>
    /// Whether the samples are floating point
    /// </summary>
    public bool Float =>
        this._form.Length == 0 ? this.WaveEncoding == 3 : this.AiffEncoding is "fl32" or "FL32" or "fl64" or "FL64";

    /// <summary>
    /// The bytes of one sample of every channel; 0 when the samples are compressed
    /// </summary>
    public int FrameBytes
    {
        get
        {
            int frame = (this.Bits + 7) / 8 * this.Channels;
            bool plain = this._form.Length == 0
                ? this.WaveEncoding is 1 or 3
                    && BinaryPrimitives.ReadUInt16LittleEndian(this._format.AsSpan(20)) == frame
                : this.Float
                    || this.AiffEncoding is "" or "NONE" or "none" or "twos" or "in24" or "in32" or "raw "
                        or "sowt" or "42ni" or "42n1" or "23ni";
            return plain ? frame : 0;
        }
    }

    /// <summary>
    /// The encoding of a WAV file: 1 for integers, 3 for floating point. An extensible format names it in its
    /// subformat.
    /// </summary>
    private ushort WaveEncoding
    {
        get
        {
            ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(this._format.AsSpan(8));
            return tag == 0xfffe && this._format.Length >= 48
                ? BinaryPrimitives.ReadUInt16LittleEndian(this._format.AsSpan(32))
                : tag;
        }
    }

    /// <summary>
    /// The compression type of an AIFF-C file; empty for AIFF
    /// </summary>
    private string AiffEncoding =>
        this._form.AsSpan().SequenceEqual("AIFC"u8) && this._format.Length >= 30
            ? System.Text.Encoding.Latin1.GetString(this._format, 26, 4)
            : string.Empty;

    #endregion
}
