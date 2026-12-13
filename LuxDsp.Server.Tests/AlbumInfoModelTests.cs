using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxHPA.Api.Json;
using System.Text.Json;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The information of an album between the control and the API
/// </summary>
public sealed class AlbumInfoModelTests
{
    #region Public methods

    /// <summary>
    /// Every value reaches the API model in its place
    /// </summary>
    [Fact]
    public void MapsEveryValue()
    {
        DateTimeOffset added = new DateTimeOffset(2024, 6, 28, 22, 53, 50, TimeSpan.Zero);
        AlbumInfo info = new AlbumInfo(2022, 1464, 8, 1, "FLAC", 44100, 16, false, added, "/mnt/storage/Music/(G)I-DLE/I NEVER DIE", 3.81);

        Assert.Equal(new M.AlbumInfo(2022, 1464, 8, 1, "FLAC", 44100, 16, false, added, "/mnt/storage/Music/(G)I-DLE/I NEVER DIE", 3.81), info.ToModel());
    }

    /// <summary>
    /// The JSON names the values in snake case, and an album of mixed formats has none of its own
    /// </summary>
    [Fact]
    public void WritesTheJsonOfTheApi()
    {
        M.AlbumInfo info = new AlbumInfo(null, 400, 2, null, null, null, null, true, null, null, null).ToModel();

        Assert.Equal(
            "{\"year\":null,\"duration\":400.0,\"tracks\":2,\"discs\":null,\"codec\":null,\"sample_rate\":null,\"bit_depth\":null,\"mixed_formats\":true,\"added\":null,\"path\":null,\"dynamic_range\":null}",
            JsonSerializer.Serialize(info, ApiJsonContext.Relaxed.AlbumInfo));
    }

    #endregion
}
