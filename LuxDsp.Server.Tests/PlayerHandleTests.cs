// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Pipeline;
using LuxDsp.Engine.Players;
using LuxHPA.Protocol.Messages;
using System.Buffers;

namespace LuxDsp.Server.Tests;

/// <summary>
/// What a player handle refuses, and what a refusal leaves
/// </summary>
public sealed class PlayerHandleTests
{
    #region Public methods

    /// <summary>
    /// A full control queue refuses a command and leaves the session as it was: the command goes out with the same id
    /// once the queue has room
    /// </summary>
    [Fact]
    public async Task AFullControlQueueLeavesTheSessionAsItWas()
    {
        FlowPlayer player = new FlowPlayer(1);
        player.Handle.Prepare(new WireU64(1), FlowPlayer.Format, new WireU64(0), new WireU64(0), new WireU64(0));
        WireU64 epoch = await player.PrepareAsync(1024);
        player.Handle.Start(epoch);

        PlayerHandleException refused = Assert.Throws<PlayerHandleException>(() => player.Handle.PauseFor(epoch, 100));
        Assert.Equal(HandleError.QueueFull, refused.Error);
        Assert.IsType<ControlMessage.Start>(await player.ReadAsync());

        WireU64 sent = player.Handle.PauseFor(epoch, 100);
        Assert.Equal(new WireU64(1), sent);
        Assert.Equal(sent, Assert.IsType<ControlMessage.PauseFor>(await player.ReadAsync()).CommandId);
    }

    /// <summary>
    /// An audio block out of sequence, out of position or beyond the credit is refused, and leaves the epoch where it
    /// was
    /// </summary>
    [Fact]
    public async Task ARefusedBlockLeavesTheEpochWhereItWas()
    {
        FlowPlayer player = new FlowPlayer(1);
        player.Handle.Prepare(new WireU64(1), FlowPlayer.Format, new WireU64(0), new WireU64(0), new WireU64(0));
        WireU64 epoch = await player.PrepareAsync(1024);

        Assert.Equal(HandleError.WrongSequence, await RefusedAsync(player, epoch, 1, 0, 1024));
        Assert.Equal(HandleError.WrongPosition, await RefusedAsync(player, epoch, 0, 8, 1024));
        Assert.Equal(HandleError.NoCredit, await RefusedAsync(player, epoch, 0, 0, 2048));
        await SendAsync(player, epoch, 0, 0, 1024);
        Assert.Equal(HandleError.NoCredit, await RefusedAsync(player, epoch, 1, 4096, 2));

        AudioOutbound sent = (await player.Audio.ReadAsync(CancellationToken.None))!.Value;
        Assert.Equal((0UL, 1024), (sent.Header.Sequence.Value, sent.Length));
        ArrayPool<byte>.Shared.Return(sent.Data!);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Sends a block of silence of <paramref name="length"/> bytes
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="epoch">The epoch</param>
    /// <param name="sequence">The sequence of the block</param>
    /// <param name="position">The position of the block</param>
    /// <param name="length">The bytes of the block, one per channel for 8 bits</param>
    private static async Task SendAsync(FlowPlayer player, WireU64 epoch, ulong sequence, ulong position, int length) =>
        await player.Handle.SendAudioAsync(
            new AudioBlock(
                epoch,
                new WireU64(sequence),
                new WireU64(position),
                (uint)length * 4,
                ArrayPool<byte>.Shared.Rent(length),
                length),
            new Notify(),
            CancellationToken.None);

    /// <summary>
    /// Why the player refuses the block that <see cref="SendAsync"/> sends
    /// </summary>
    /// <param name="player">The player</param>
    /// <param name="epoch">The epoch</param>
    /// <param name="sequence">The sequence of the block</param>
    /// <param name="position">The position of the block</param>
    /// <param name="length">The bytes of the block</param>
    /// <returns>The reason</returns>
    private static async Task<HandleError> RefusedAsync(
        FlowPlayer player, WireU64 epoch, ulong sequence, ulong position, int length)
    {
        PlayerHandleException refused = await Assert.ThrowsAsync<PlayerHandleException>(
            () => SendAsync(player, epoch, sequence, position, length));
        return refused.Error;
    }

    #endregion
}
