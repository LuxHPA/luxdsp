// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;

namespace LuxDsp.Sources.Queue.Tests;

/// <summary>
/// The formats of the albums, read once until the library changes
/// </summary>
public sealed class AlbumFormatCacheTests
{
    #region Public methods

    /// <summary>
    /// A format being read when the library changes is not kept, and one read after the change is
    /// </summary>
    [Fact]
    public async Task AFormatOfTheLibraryBeforeIsNotKept()
    {
        TrackFormat before = new TrackFormat("FLAC", 44100, 16);
        TrackFormat after = new TrackFormat("FLAC", 96000, 24);
        TaskCompletionSource<TrackFormat> slow = new TaskCompletionSource<TrackFormat>();
        Queue<Task<TrackFormat>> reads = new Queue<Task<TrackFormat>>([slow.Task, Task.FromResult(after)]);
        AlbumFormatCache formats = new AlbumFormatCache((_, _) => reads.Dequeue());
        Task<TrackFormat> reading = formats.GetAsync("1", CancellationToken.None);
        formats.Clear();
        slow.SetResult(before);
        Assert.Equal(before, await reading);
        Assert.Equal(after, await formats.GetAsync("1", CancellationToken.None));
        Assert.Equal(after, await formats.GetAsync("1", CancellationToken.None));
    }

    #endregion
}
