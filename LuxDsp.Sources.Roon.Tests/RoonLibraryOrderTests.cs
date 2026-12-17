using LuxDsp.Control;
using LuxHPA.RoonBroker.Api;

namespace LuxDsp.Sources.Roon.Tests;

/// <summary>
/// The orders of the lists of the library and the parameters of the playing as the Core takes them
/// </summary>
public sealed class RoonLibraryOrderTests
{
    #region Public methods

    /// <summary>
    /// Each order of the albums is an ordering of the Core, the newest and the most played first
    /// </summary>
    [Fact]
    public void AlbumsSortByTheOrderingsOfTheCore()
    {
        Assert.Equal(
            new Ordering<AlbumOrdering>[]
            {
                new Ordering<AlbumOrdering>(AlbumOrdering.Title, null),
                new Ordering<AlbumOrdering>(AlbumOrdering.Title, null),
                new Ordering<AlbumOrdering>(AlbumOrdering.MainPerformerName, null),
                new Ordering<AlbumOrdering>(AlbumOrdering.Date, OrderingDirection.Ascending),
                new Ordering<AlbumOrdering>(AlbumOrdering.ImportDate, OrderingDirection.Descending),
                new Ordering<AlbumOrdering>(AlbumOrdering.MostPlayed, OrderingDirection.Descending),
            },
            new LibrarySort?[] { null, LibrarySort.Name, LibrarySort.Artist, LibrarySort.Year, LibrarySort.Added, LibrarySort.MostPlayed }
                .Select(sort => RoonPlayerControl.AlbumsBy(sort))
                .Select(ordering => new Ordering<AlbumOrdering>(ordering.Ordering, ordering.Direction)));
        Assert.Throws<ControlException>(() => RoonPlayerControl.AlbumsBy(LibrarySort.Album));
    }

    /// <summary>
    /// The artists sort by name, or most played first
    /// </summary>
    [Fact]
    public void ArtistsSortByNameOrPlays()
    {
        Assert.Equal(
            new Ordering<PerformerOrdering>[]
            {
                new Ordering<PerformerOrdering>(PerformerOrdering.Name, null),
                new Ordering<PerformerOrdering>(PerformerOrdering.Name, null),
                new Ordering<PerformerOrdering>(PerformerOrdering.MostPlayed, OrderingDirection.Descending),
            },
            new LibrarySort?[] { null, LibrarySort.Name, LibrarySort.MostPlayed }
                .Select(sort => RoonPlayerControl.ArtistsBy(sort))
                .Select(ordering => new Ordering<PerformerOrdering>(ordering.Ordering, ordering.Direction)));
        Assert.Throws<ControlException>(() => RoonPlayerControl.ArtistsBy(LibrarySort.Year));
    }

    /// <summary>
    /// Each order of the tracks is an ordering of the Core, the newest and the most played first
    /// </summary>
    [Fact]
    public void TracksSortByTheOrderingsOfTheCore()
    {
        Assert.Equal(
            new Ordering<TrackOrdering>[]
            {
                new Ordering<TrackOrdering>(TrackOrdering.TrackTitle, null),
                new Ordering<TrackOrdering>(TrackOrdering.AlbumTitle, null),
                new Ordering<TrackOrdering>(TrackOrdering.AlbumPerformedBy, null),
                new Ordering<TrackOrdering>(TrackOrdering.Date, OrderingDirection.Ascending),
                new Ordering<TrackOrdering>(TrackOrdering.ImportDate, OrderingDirection.Descending),
                new Ordering<TrackOrdering>(TrackOrdering.PlayCount, OrderingDirection.Descending),
            },
            new LibrarySort[] { LibrarySort.Name, LibrarySort.Album, LibrarySort.Artist, LibrarySort.Year, LibrarySort.Added, LibrarySort.MostPlayed }
                .Select(sort => RoonPlayerControl.TracksBy(sort))
                .Select(ordering => new Ordering<TrackOrdering>(ordering.Ordering, ordering.Direction)));
    }

    /// <summary>
    /// The shuffled playing plays now with the shuffle of the Core, the other actions without it
    /// </summary>
    [Fact]
    public void OnlyTheShuffledPlayingShuffles()
    {
        Assert.Equal(
            new Play[]
            {
                new Play(PlayPriority.Now, null),
                new Play(PlayPriority.Next, null),
                new Play(PlayPriority.Queue, null),
                new Play(PlayPriority.Now, true),
            },
            new ItemAction[] { ItemAction.PlayNow, ItemAction.PlayNext, ItemAction.AddToQueue, ItemAction.PlayShuffled }
                .Select(RoonPlayerControl.ParametersOf)
                .Select(parameters => new Play(parameters.Priority, parameters.Shuffle)));
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// An ordering of the Core and its direction
    /// </summary>
    /// <param name="Key">The key of the ordering</param>
    /// <param name="Direction">The direction; <see langword="null"/> for the one of the Core</param>
    /// <typeparam name="T">The keys of the list</typeparam>
    private sealed record Ordering<T>(T? Key, OrderingDirection? Direction) where T : struct, Enum;

    /// <summary>
    /// How the Core plays an item
    /// </summary>
    /// <param name="Priority">Now, next or at the end of the queue</param>
    /// <param name="Shuffle">Whether the item plays shuffled; <see langword="null"/> when not asked</param>
    private sealed record Play(PlayPriority? Priority, bool? Shuffle);

    #endregion
}
