// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

namespace LuxDsp.Ui.Services;

/// <summary>
/// The values a draft chooses among, read from the music server: they count only for the server they were read from
/// </summary>
/// <typeparam name="TServer">What tells a server from another</typeparam>
/// <typeparam name="TItem">A value</typeparam>
public sealed class ServerChoices<TServer, TItem>
    where TServer : class, IEquatable<TServer>
{
    #region Fields

    /// <summary>
    /// The values last read
    /// </summary>
    private IReadOnlyList<TItem> _items = [];

    /// <summary>
    /// The server they were read from; <see langword="null"/> before the first read
    /// </summary>
    private TServer? _server;

    #endregion

    #region Public methods

    /// <summary>
    /// Reads the values
    /// </summary>
    /// <param name="server">The server they are read from</param>
    /// <param name="read">Reads them</param>
    public async Task ReadAsync(TServer server, Func<Task<List<TItem>>> read)
    {
        this.Reading = true;
        try
        {
            this._items = await read();
            this._server = server;
        }
        finally
        {
            this.Reading = false;
        }
    }

    /// <summary>
    /// Forgets the values
    /// </summary>
    public void Forget() => this._server = null;

    /// <summary>
    /// Whether the values were read from a server
    /// </summary>
    /// <param name="server">The server, or <see langword="null"/> while the fields do not tell</param>
    /// <returns>Whether they were</returns>
    public bool IsRead(TServer? server) => server is not null && server.Equals(this._server);

    /// <summary>
    /// The values of a server
    /// </summary>
    /// <param name="server">The server, or <see langword="null"/> while the fields do not tell</param>
    /// <returns>The values; none when they were read from another server or not at all</returns>
    public IReadOnlyList<TItem> Of(TServer? server) => this.IsRead(server) ? this._items : [];

    #endregion

    #region Properties

    /// <summary>
    /// A read is in flight
    /// </summary>
    public bool Reading { get; private set; }

    #endregion
}
