// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Protocol.Framing;
using LuxHPA.Protocol.Messages;
using System.Buffers;

namespace LuxDsp.Engine.Players;

/// <summary>
/// The audio blocks of the current epoch sent and not yet consumed by the player, kept to be sent again when its
/// session resumes. The blocks go into a ring of bytes sized at the first credit of the epoch, the window of the player:
/// the credit lets the blocks the player has not consumed take at most the window, so the ring holds them all. A block
/// is stored whole, never across the end of the ring. Under the lock of the flow
/// </summary>
internal sealed class RetainedAudio
{
    #region Constants

    /// <summary>
    /// The largest window the ring follows: the pool of a player goes up to 64 MB
    /// </summary>
    private const ulong MaxWindow = 64 * 1024 * 1024;

    /// <summary>
    /// The bytes of a block, on average, that the index of the blocks is sized for: an Opus packet is a few hundred
    /// </summary>
    private const ulong IndexedBlockBytes = 256;

    #endregion

    #region Fields

    /// <summary>
    /// The ring of the bytes of the blocks
    /// </summary>
    private byte[] _ring = [];

    /// <summary>
    /// Where each block starts, counted on the bytes written into the ring since the epoch opened, by sequence modulo
    /// the length of the index
    /// </summary>
    private ulong[] _starts = [];

    /// <summary>
    /// The position of each block, by sequence modulo the length of the index
    /// </summary>
    private ulong[] _positions = [];

    /// <summary>
    /// The units of each block, by sequence modulo the length of the index
    /// </summary>
    private uint[] _units = [];

    /// <summary>
    /// The bytes of each block, by sequence modulo the length of the index
    /// </summary>
    private int[] _lengths = [];

    /// <summary>
    /// The epoch of the blocks, zero before the first
    /// </summary>
    private ulong _epoch;

    /// <summary>
    /// The sequence of the next block
    /// </summary>
    private ulong _next;

    /// <summary>
    /// The bytes written into the ring since the epoch opened, with the ends of the ring skipped
    /// </summary>
    private ulong _written;

    #endregion

    #region Public methods

    /// <summary>
    /// Opens <paramref name="epoch"/> with the window of its first credit; the blocks of the epoch before go
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <param name="window">The first credit of the epoch</param>
    /// <param name="maxPayload">The largest block the player takes</param>
    public void Open(ulong epoch, ulong window, uint maxPayload)
    {
        // Room for two blocks more than the window: a block skips the end of the ring when it does not fit there
        int bytes = (int)(Math.Min(window, MaxWindow) + 2 * (ulong)maxPayload);
        int count = (int)(Math.Min(window, MaxWindow) / IndexedBlockBytes) + 64;
        if (this._ring.Length != bytes)
            this._ring = new byte[bytes];
        if (this._starts.Length != count)
        {
            this._starts = new ulong[count];
            this._positions = new ulong[count];
            this._units = new uint[count];
            this._lengths = new int[count];
        }
        this._epoch = epoch;
        this._next = 0;
        this._written = 0;
    }

    /// <summary>
    /// Keeps a block sent in the open epoch
    /// </summary>
    /// <param name="block">The block, the next of the epoch</param>
    public void Keep(in AudioBlock block)
    {
        if (block.Epoch.Value != this._epoch)
            return;
        // A block larger than the ring, after the player raised its payload, leaves the epoch without blocks to resume
        if (block.Length > this._ring.Length)
        {
            this._epoch = 0;
            return;
        }
        ulong offset = this._written % (ulong)this._ring.Length;
        if (offset + (ulong)block.Length > (ulong)this._ring.Length)
        {
            this._written += (ulong)this._ring.Length - offset;
            offset = 0;
        }
        int slot = (int)(this._next % (ulong)this._starts.Length);
        block.Data.AsSpan(0, block.Length).CopyTo(this._ring.AsSpan((int)offset));
        this._starts[slot] = this._written;
        this._positions[slot] = block.Position.Value;
        this._units[slot] = block.Units;
        this._lengths[slot] = block.Length;
        this._written += (ulong)block.Length;
        this._next++;
    }

    /// <summary>
    /// Whether the ring still holds every block of <paramref name="epoch"/> from <paramref name="from"/> on
    /// </summary>
    /// <param name="epoch">The epoch</param>
    /// <param name="from">The first block</param>
    /// <returns>Whether the blocks can be sent again</returns>
    public bool Holds(ulong epoch, ulong from)
    {
        if (epoch != this._epoch || from > this._next)
            return false;
        if (from == this._next)
            return true;
        if (this._next - from > (ulong)this._starts.Length)
            return false;
        return this._written - this._starts[(int)(from % (ulong)this._starts.Length)] <= (ulong)this._ring.Length;
    }

    /// <summary>
    /// Writes a kept block as an audio frame
    /// </summary>
    /// <param name="session">The session of the player</param>
    /// <param name="sequence">The block, one that <see cref="Holds"/> covers</param>
    /// <param name="output">Where the frame goes</param>
    public void Write(SessionId session, ulong sequence, IBufferWriter<byte> output)
    {
        int slot = (int)(sequence % (ulong)this._starts.Length);
        int offset = (int)(this._starts[slot] % (ulong)this._ring.Length);
        AudioHeader header = new AudioHeader(session, new WireU64(this._epoch), new WireU64(sequence), new WireU64(this._positions[slot]), this._units[slot]);
        FrameWriter.WriteAudio(header, this._ring.AsSpan(offset, this._lengths[slot]), output);
    }

    #endregion
}
