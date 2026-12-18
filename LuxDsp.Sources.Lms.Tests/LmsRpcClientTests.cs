// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using Microsoft.AspNetCore.Http;

namespace LuxDsp.Sources.Lms.Tests;

/// <summary>
/// The JSON-RPC client of LMS against a fake server that answers with the captures of LMS
/// </summary>
public sealed class LmsRpcClientTests : IAsyncLifetime
{
    #region Constants

    /// <summary>
    /// The player of the requests
    /// </summary>
    private const string Player = "02:00:00:00:00:01";

    #endregion

    #region Fields

    /// <summary>
    /// The HTTP client of the clients under test
    /// </summary>
    private readonly HttpClient _http = new HttpClient();

    /// <summary>
    /// The fake server
    /// </summary>
    private FakeLms _lms = null!;

    /// <summary>
    /// The answer of the fake server to every request
    /// </summary>
    private string _answer = string.Empty;

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the fake server, which answers with <see cref="_answer"/>
    /// </summary>
    public async Task InitializeAsync()
    {
        this._lms = await FakeLms.StartAsync(null);
        this._lms.JsonRpc = async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(this._answer);
        };
    }

    /// <summary>
    /// Releases the HTTP client and stops the fake server
    /// </summary>
    public async Task DisposeAsync()
    {
        this._http.Dispose();
        await this._lms.DisposeAsync();
    }

    /// <summary>
    /// The status of a player is read with its fields and its playlist
    /// </summary>
    [Fact]
    public async Task StatusIsRead()
    {
        this._answer = Fixture.Text("JsonRpc/status.json");

        LmsPlayerStatus status = await this.Client().GetStatusAsync(Player, 0, 3);

        Assert.Equal("Studio", status.PlayerName);
        Assert.True(status.PlayerConnected);
        Assert.True(status.Power);
        Assert.Equal(LmsPlayMode.Play, status.Mode);
        Assert.True(status.WaitingToPlay);
        Assert.Equal(0, status.Time);
        Assert.Equal(24.5, status.Duration);
        Assert.True(status.CanSeek);
        Assert.Equal(35, status.MixerVolume);
        Assert.Equal(LmsRepeat.All, status.Repeat);
        Assert.Equal(LmsShuffle.Songs, status.Shuffle);
        Assert.Equal(1, status.PlaylistCurrentIndex);
        Assert.Equal(1796426023.46259, status.PlaylistTimestamp);
        Assert.Equal(3, status.PlaylistTracks);
        Assert.True(status.DigitalVolumeControl);
        Assert.NotNull(status.Playlist);
        Assert.Equal(3, status.Playlist.Count);

        LmsTrack first = status.Playlist[0];
        Assert.Equal(0, first.PlaylistIndex);
        Assert.Equal("4", first.Id);
        Assert.Equal("Intro", first.Title);
        Assert.Equal("Città Aperta", first.Artist);
        Assert.Equal("4", first.ArtistId);
        Assert.Equal("3", first.AlbumId);
        Assert.Equal(9.3, first.Duration);
        Assert.Equal("a1669444", first.CoverId);
        Assert.Equal("1", first.TrackNumber);
        Assert.False(first.Remote);

        Assert.Equal("2", status.Playlist[1].TrackNumber);
        LmsTrack last = status.Playlist[2];
        Assert.Equal("6", last.Id);
        Assert.Equal("Ensemble Lago", last.Artist);
        Assert.Equal("4", last.AlbumId);
        Assert.Null(last.CoverId);
    }

    /// <summary>
    /// The source of Don't Stop The Music is read, and is absent when off or unset
    /// </summary>
    [Fact]
    public async Task DontStopTheMusicProviderIsRead()
    {
        this._answer = Fixture.Text("JsonRpc/dontstopthemusic_provider.json");
        Assert.Equal("PLUGIN_RANDOM_TRACK", await this.Client().GetDontStopTheMusicProviderAsync(Player));

        this._answer = Fixture.Text("JsonRpc/dontstopthemusic_off.json");
        Assert.Null(await this.Client().GetDontStopTheMusicProviderAsync(Player));

        this._answer = Fixture.Text("JsonRpc/dontstopthemusic_unset.json");
        Assert.Null(await this.Client().GetDontStopTheMusicProviderAsync(Player));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A client of the fake server
    /// </summary>
    /// <returns>The client, with the HTTP client of the test</returns>
    private LmsRpcClient Client()
    {
        return new LmsRpcClient(this._lms.Server, this._http);
    }

    #endregion
}
