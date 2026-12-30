// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources.Tests;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;

namespace LuxDsp.Sources.Plex.Tests;

/// <summary>
/// A Plex server, with <c>plex.tv</c> under a path of its own: each test sets the answers it needs
/// </summary>
internal sealed class FakePlex : FakeRestServer
{
    #region Constants

    /// <summary>
    /// The id of the server
    /// </summary>
    public const string Id = "0a1b2c";

    /// <summary>
    /// The name of the server
    /// </summary>
    public const string Name = "Home";

    /// <summary>
    /// The token of the account
    /// </summary>
    public const string AccountToken = "account-token";

    /// <summary>
    /// The token of the account for the server
    /// </summary>
    public const string ServerToken = "server-token";

    /// <summary>
    /// The path <c>plex.tv</c> is under
    /// </summary>
    public const string PlexTv = "plex.tv/";

    /// <summary>
    /// The start of a login
    /// </summary>
    public const string StartPin = $"POST {PlexTv}api/v2/pins";

    /// <summary>
    /// The read of the PIN of <see cref="Pin"/>
    /// </summary>
    public const string ReadPin = $"GET {PlexTv}api/v2/pins/7";

    /// <summary>
    /// The read of the devices of the account
    /// </summary>
    public const string Resources = $"GET {PlexTv}api/v2/resources";

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the server, with the libraries <c>1</c> and <c>2</c> of music and <c>3</c> of films
    /// </summary>
    private FakePlex()
    {
        this.Answers["GET identity"] = _ => Identity("1.43.6.11212-abcdef");
        this.Answers["GET library/sections"] = _ => Container(
            """
            "Directory":[{"key":"1","type":"artist","title":"One","contentChangedAt":1},
            {"key":"2","type":"artist","title":"Two","contentChangedAt":1},{"key":"3","type":"movie","title":"Films"}]
            """);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// Starts the server and a source of it
    /// </summary>
    /// <param name="musicFolders">The ids of the music libraries chosen</param>
    /// <returns>The server</returns>
    public static async Task<FakePlex> StartAsync(params string[] musicFolders)
    {
        FakePlex fake = new FakePlex();
        await fake.StartAsync(address =>
        {
            fake.Address = new Uri(address, Under);
            fake.Settings = new PlexSourceSettings(
                new PlexServer(fake.Address, null, Id, Name, "lux"),
                new PlexLogin(AccountToken, ServerToken),
                [.. musicFolders.Select(id => new MusicFolder(id, id))]);
            return fake.StartSource();
        });
        return fake;
    }

    /// <summary>
    /// Starts another source of the server
    /// </summary>
    /// <returns>The source</returns>
    public ISource StartSource() =>
        new PlexSourceProvider(NullLogger.Instance, this.PlexTvAddresses).Start(this.Settings);

    /// <summary>
    /// The JSON of an answer
    /// </summary>
    /// <param name="content">The content of the container</param>
    /// <returns>The answer</returns>
    public static string Container(string content) => "{\"MediaContainer\":{" + content + "}}";

    /// <summary>
    /// The JSON of who the server is
    /// </summary>
    /// <param name="version">Its version</param>
    /// <param name="id">Its id</param>
    /// <returns>The answer</returns>
    public static string Identity(string version, string id = Id) =>
        Container($"\"machineIdentifier\":\"{id}\",\"version\":\"{version}\"");

    /// <summary>
    /// The JSON of a PIN
    /// </summary>
    /// <param name="token">The token of the account; <see langword="null"/> until the user approves</param>
    /// <returns>The answer</returns>
    public static string Pin(string? token) =>
        $$"""{"id":7,"code":"AB2D","authToken":{{JsonSerializer.Serialize(token)}} }""";

    /// <summary>
    /// The JSON of a server among the devices of the account
    /// </summary>
    /// <param name="id">The id</param>
    /// <param name="name">The name</param>
    /// <param name="token">The token of the account for it</param>
    /// <param name="connections">The JSON of its addresses</param>
    /// <returns>The device</returns>
    public static string Device(string id, string name, string token, params IEnumerable<string> connections) =>
        $$"""
        {"name":"{{name}}","clientIdentifier":"{{id}}","provides":"server","owned":true,"accessToken":"{{token}}",
        "httpsRequired":true,"connections":[{{string.Join(',', connections)}}]}
        """;

    /// <summary>
    /// The JSON of an address of a device
    /// </summary>
    /// <param name="address">The address</param>
    /// <param name="local">Whether it is in the network of the device</param>
    /// <param name="relay">Whether it goes through the servers of Plex</param>
    /// <returns>The address</returns>
    public static string Connection(string address, bool local = false, bool relay = false) =>
        $$"""
        {"uri":"{{address}}","address":"a","port":1,"local":{{JsonSerializer.Serialize(local)}},
        "relay":{{JsonSerializer.Serialize(relay)}} }
        """;

    /// <summary>
    /// The JSON of a page of a list
    /// </summary>
    /// <param name="request">The request, with the page</param>
    /// <param name="total">The items of the list</param>
    /// <param name="item">The JSON of the item of an index</param>
    /// <returns>The answer</returns>
    public static string List(RestRequest request, int total, Func<int, string> item)
    {
        string items = Page(
            total, request.Query["X-Plex-Container-Start"], request.Query["X-Plex-Container-Size"], item);
        return Container($"\"totalSize\":{total},\"Metadata\":[{items}]");
    }

    /// <summary>
    /// The JSON of a track with a file
    /// </summary>
    /// <param name="id">The id</param>
    /// <param name="more">Other fields, each followed by a comma</param>
    /// <returns>The track</returns>
    public static string Track(int id, string more = "") =>
        $$"""
        {"ratingKey":"{{id}}","title":"Song {{id}}","duration":60000,{{more}}
        "Media":[{"Part":[{"key":"/library/parts/{{id}}/file.flac","file":"/music/{{id}}.flac"}]}]}
        """;

    #endregion

    #region Properties

    /// <summary>
    /// The address of the server
    /// </summary>
    public Uri Address { get; private set; } = null!;

    /// <summary>
    /// The settings of the source
    /// </summary>
    public PlexSourceSettings Settings { get; private set; } = null!;

    /// <inheritdoc/>
    protected override string Done => Container("\"size\":0");

    /// <summary>
    /// The addresses of <c>plex.tv</c>
    /// </summary>
    public PlexTvAddresses PlexTvAddresses
    {
        get
        {
            Uri plexTv = new Uri(this.Address, PlexTv);
            return new PlexTvAddresses(plexTv, plexTv);
        }
    }

    #endregion
}
