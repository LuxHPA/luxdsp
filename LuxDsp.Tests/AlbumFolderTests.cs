using LuxDsp.Control;

namespace LuxDsp.Tests;

/// <summary>
/// The folder of an album: the deepest one that holds the files of all its tracks
/// </summary>
public sealed class AlbumFolderTests
{
    #region Public methods

    /// <summary>
    /// The folder of the files, the one above the folders of the discs, or one up the tree, with either separator
    /// </summary>
    /// <param name="folder">The folder expected</param>
    /// <param name="files">The paths of the files</param>
    [Theory]
    [InlineData("/music/Astra/Porto", "/music/Astra/Porto/01.flac", "/music/Astra/Porto/02.flac")]
    [InlineData("/music/Astra/Porto", "/music/Astra/Porto/CD1/01.flac", "/music/Astra/Porto/CD2/01.flac")]
    [InlineData("/music/Astra/Porto", "/music/Astra/Porto/01.flac", "/music/Astra/Porto/Bonus/01.flac")]
    [InlineData("/music/Astra", "/music/Astra/Porto/01.flac", "/music/Astra/Porto Bonus/01.flac")]
    [InlineData(@"C:\Music\Astra\Porto", @"C:\Music\Astra\Porto\CD1\01.flac", @"C:\Music\Astra\Porto\CD2\01.flac")]
    public void FolderHoldsAllTheFiles(string folder, params string[] files)
    {
        Assert.Equal(folder, AlbumInfo.FolderOf(files));
    }

    /// <summary>
    /// Without files, or with files that share no folder, there is no folder
    /// </summary>
    [Fact]
    public void FilesWithoutACommonFolderHaveNone()
    {
        Assert.Null(AlbumInfo.FolderOf([]));
        Assert.Null(AlbumInfo.FolderOf([@"C:\Music\01.flac", @"D:\Music\01.flac"]));
    }

    #endregion
}
