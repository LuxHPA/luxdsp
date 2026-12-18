// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol.Messages;
using System.Buffers;
using System.Buffers.Binary;

namespace LuxDsp.Engine.Pipeline;

/// <summary>
/// The packets of the Ogg Opus stream a chain writes (RFC 7845): the identification header is checked against the
/// stream the epoch declared, the comment header is skipped, and the audio packets come out whole, also when they span
/// pages. The granule position of the last page tells how many of the units the packets decode to are padding.
/// </summary>
internal sealed class OggOpusReader
{
    #region Constants

    /// <summary>
    /// Bytes of a page header before its segment table
    /// </summary>
    private const int PageHeaderBytes = 27;

    /// <summary>
    /// The flag of a page that continues the last packet of the page before
    /// </summary>
    private const byte ContinuedFlag = 0x01;

    /// <summary>
    /// The flag of the first page of the stream
    /// </summary>
    private const byte FirstFlag = 0x02;

    /// <summary>
    /// The flag of the last page of the stream
    /// </summary>
    private const byte LastFlag = 0x04;

    /// <summary>
    /// Bytes of the identification header of a stream of mapping family 0
    /// </summary>
    private const int HeadBytes = 19;

    #endregion

    #region Fields

    /// <summary>
    /// The audio packets the last page completed, one after the other
    /// </summary>
    private readonly ArrayBufferWriter<byte> _packets = new ArrayBufferWriter<byte>();

    /// <summary>
    /// The lengths and the units of the packets in <see cref="_packets"/>
    /// </summary>
    private readonly List<PacketSize> _sizes = new List<PacketSize>();

    /// <summary>
    /// The start of the packet that the next page continues
    /// </summary>
    private readonly ArrayBufferWriter<byte> _partial = new ArrayBufferWriter<byte>();

    /// <summary>
    /// The pre-skip the stream must declare
    /// </summary>
    private readonly uint _codecDelay;

    /// <summary>
    /// The serial number of the stream, from its first page
    /// </summary>
    private uint _serial;

    /// <summary>
    /// The sequence number the next page must carry
    /// </summary>
    private uint _nextPage;

    /// <summary>
    /// Headers read: 0 before the identification header, 1 before the comment header, 2 in the audio
    /// </summary>
    private int _headers;

    /// <summary>
    /// Units the audio packets read so far decode to
    /// </summary>
    private ulong _units;

    #endregion

    #region Constructor

    /// <summary>
    /// A reader of a stream that must declare <paramref name="codecDelay"/> units of pre-skip
    /// </summary>
    /// <param name="codecDelay">The pre-skip the epoch declared to the player</param>
    public OggOpusReader(uint codecDelay)
    {
        this._codecDelay = codecDelay;
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the next page of <paramref name="buffer"/> when it holds a whole one, and moves past it. The audio packets
    /// it completes are in <see cref="Packets"/> until the next page.
    /// </summary>
    /// <param name="buffer">The output of the chain not read yet</param>
    /// <returns>Whether a whole page was read</returns>
    /// <exception cref="InvalidOperationException">The output is not the Ogg Opus stream of the epoch</exception>
    public bool TryReadPage(ref ReadOnlySequence<byte> buffer)
    {
        if (buffer.Length < PageHeaderBytes)
            return false;
        Span<byte> header = stackalloc byte[PageHeaderBytes + byte.MaxValue];
        buffer.Slice(0, PageHeaderBytes).CopyTo(header);
        if (!header.StartsWith("OggS"u8) || header[4] != 0)
            throw new InvalidOperationException("SoX Opus output is not an Ogg page");
        int segments = header[26];
        if (buffer.Length < PageHeaderBytes + segments)
            return false;
        Span<byte> table = header.Slice(PageHeaderBytes, segments);
        buffer.Slice(PageHeaderBytes, segments).CopyTo(table);
        long bodyBytes = 0;
        foreach (byte lacing in table)
            bodyBytes += lacing;
        long pageBytes = PageHeaderBytes + segments + bodyBytes;
        if (buffer.Length < pageBytes)
            return false;

        byte flags = header[5];
        long granule = BinaryPrimitives.ReadInt64LittleEndian(header.Slice(6));
        uint serial = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(14));
        uint sequence = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(18));
        bool first = this._nextPage == 0;
        if (first != ((flags & FirstFlag) != 0) || (!first && serial != this._serial) || sequence != this._nextPage)
            throw new InvalidOperationException("SoX Opus output is not one Ogg stream");
        if (this.Ended)
            throw new InvalidOperationException("SoX Opus output goes on after its last page");
        if (((flags & ContinuedFlag) != 0) != (this._partial.WrittenCount > 0))
            throw new InvalidOperationException("SoX Opus output breaks a packet across pages");
        this._serial = serial;
        this._nextPage++;

        this._packets.ResetWrittenCount();
        this._sizes.Clear();
        ReadOnlySequence<byte> body = buffer.Slice(PageHeaderBytes + segments, bodyBytes);
        long offset = 0;
        foreach (byte lacing in table)
        {
            ReadOnlySequence<byte> segment = body.Slice(offset, lacing);
            offset += lacing;
            segment.CopyTo(this._partial.GetSpan(lacing));
            this._partial.Advance(lacing);
            // A segment shorter than 255 bytes ends its packet
            if (lacing < byte.MaxValue)
            {
                this.TakePacket(this._partial.WrittenSpan);
                this._partial.ResetWrittenCount();
            }
        }
        buffer = buffer.Slice(pageBytes);

        if ((flags & LastFlag) != 0)
        {
            if (this._headers < 2 || this._partial.WrittenCount > 0 || granule < 0 || (ulong)granule > this._units)
                throw new InvalidOperationException("SoX Opus output ends with an invalid last page");
            this.Padding = this._units - (ulong)granule;
            this.Ended = true;
        }
        return true;
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Takes a whole packet: the two headers are checked in turn, every packet after them is audio
    /// </summary>
    /// <param name="packet">The packet</param>
    /// <exception cref="InvalidOperationException">A header is not the one of the epoch, or an audio packet is invalid</exception>
    private void TakePacket(ReadOnlySpan<byte> packet)
    {
        switch (this._headers)
        {
            case 0:
                if (packet.Length < HeadBytes
                    || !packet.StartsWith("OpusHead"u8)
                    || (packet[8] & 0xF0) != 0
                    || packet[9] != PipelineFormat.OutputChannels
                    || BinaryPrimitives.ReadUInt16LittleEndian(packet.Slice(10)) != this._codecDelay
                    || BinaryPrimitives.ReadInt16LittleEndian(packet.Slice(16)) != 0
                    || packet[18] != 0)
                {
                    throw new InvalidOperationException("SoX Opus header does not match the stream of the epoch");
                }
                this._headers = 1;
                return;
            case 1:
                if (!packet.StartsWith("OpusTags"u8))
                    throw new InvalidOperationException("SoX Opus output has no comment header");
                this._headers = 2;
                return;
        }
        uint units = AudioFormat.Opus.PacketUnits(packet);
        if (units == 0 || packet.Length > ushort.MaxValue)
            throw new InvalidOperationException("SoX Opus output has an invalid packet");
        this._units += units;
        packet.CopyTo(this._packets.GetSpan(packet.Length));
        this._packets.Advance(packet.Length);
        this._sizes.Add(new PacketSize(packet.Length, units));
    }

    #endregion

    #region Properties

    /// <summary>
    /// The audio packets the last page completed, one after the other
    /// </summary>
    public ReadOnlyMemory<byte> Packets => this._packets.WrittenMemory;

    /// <summary>
    /// The lengths and the units of the packets in <see cref="Packets"/>, in their order
    /// </summary>
    public IReadOnlyList<PacketSize> Sizes => this._sizes;

    /// <summary>
    /// The last page has been read
    /// </summary>
    public bool Ended { get; private set; }

    /// <summary>
    /// Units at the end of the last packets that are not part of the stream, once <see cref="Ended"/>
    /// </summary>
    public ulong Padding { get; private set; }

    #endregion
}

/// <summary>
/// The size of an Opus packet
/// </summary>
/// <param name="Length">Its bytes</param>
/// <param name="Units">The units it decodes to</param>
internal readonly record struct PacketSize(int Length, uint Units);
