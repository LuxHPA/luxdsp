// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxHPA.RoonBroker.Tests;

namespace LuxDsp.Sources.Roon.Tests;

/// <summary>
/// The queue of a zone while an item takes its place
/// </summary>
public sealed class RoonPlayTests
{
    #region Public methods

    /// <summary>
    /// An item that cannot play leaves the queue and what plays as they are
    /// </summary>
    /// <param name="itemRef">The reference of the item</param>
    /// <param name="from">The index of the track the playing starts from</param>
    /// <param name="known">The method that finds the item itself, for one with nothing to play</param>
    /// <param name="id">The id of the item found</param>
    [Theory]
    [InlineData("track:7", null, null, 0)]
    [InlineData("track:none", null, null, 0)]
    [InlineData("album:8", null, null, 0)]
    [InlineData("album:8", 0, null, 0)]
    [InlineData("album:8", 0, "GetAlbumLite", 240)]
    [InlineData("artist:9", null, null, 0)]
    [InlineData("genre:Jazz", null, "VirtualAlbumQuery", 292)]
    [InlineData("playlist:A1", null, null, 0)]
    [InlineData("playlist:A1", 2, "GetPlaylist", 201)]
    [InlineData("station:01", null, null, 0)]
    public async Task AnItemThatCannotPlayLeavesTheQueue(string itemRef, int? from, string? known, int id)
    {
        await using ConnectedControl roon = await ConnectedControl.StartAsync();
        Dictionary<string, ulong> answers = new Dictionary<string, ulong> { ["GetItems"] = 291 };
        if (known is not null)
            answers[known] = (ulong)id;
        roon.Answers(answers);

        ControlException refused = await Assert.ThrowsAsync<ControlException>(() => roon.Control.PlayAsync(
            ConnectedControl.PlayerId, new ItemPlay(itemRef, ItemAction.PlayNow, from), roon.Core.Token));

        Assert.Equal(ControlErrorKind.NotFound, refused.Kind);
        await roon.Core.Session.PingAsync(roon.Core.Token);
        Assert.DoesNotContain("RemoveAll", Methods(roon.Core));
    }

    /// <summary>
    /// An item found takes the place of the queue right before it plays; one queued leaves it
    /// </summary>
    /// <param name="action">What plays the item</param>
    /// <param name="replaces">Whether it takes the place of the queue</param>
    [Theory]
    [InlineData(ItemAction.PlayNow, true)]
    [InlineData(ItemAction.PlayShuffled, true)]
    [InlineData(ItemAction.PlayNext, false)]
    [InlineData(ItemAction.AddToQueue, false)]
    public async Task AnItemFoundTakesThePlaceOfTheQueue(ItemAction action, bool replaces)
    {
        await using ConnectedControl roon = await ConnectedControl.StartAsync();
        roon.Answers(new Dictionary<string, ulong> { ["GetAlbumLite"] = 240 });

        await roon.Control.PlayAsync(ConnectedControl.PlayerId, new ItemPlay("album:8", action), roon.Core.Token);

        string[] expected = replaces ? ["GetAlbumLite", "RemoveAll", "PlayAlbum"] : ["GetAlbumLite", "PlayAlbum"];
        Assert.Equal(expected, Methods(roon.Core));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The methods the Core was called with
    /// </summary>
    /// <param name="core">The Core</param>
    /// <returns>The names, in the order of the calls</returns>
    private static string[] Methods(TestCore core) =>
        [.. core.CallLog.Select(call => ConnectedControl.MethodOf(call.Signature))];

    #endregion
}
