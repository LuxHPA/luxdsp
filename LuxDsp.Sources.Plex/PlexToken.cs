// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using System.Net;

namespace LuxDsp.Sources.Plex;

/// <summary>
/// Puts the token of the server in its requests. A token the server refuses is asked again to <c>plex.tv</c>, and the
/// request goes out once more with the new one; when the account has no other, the refusal stays. While <c>plex.tv</c>
/// does not answer, the request fails without a refusal, as a new token may still come. The request of
/// <see cref="PlexClient.Identity"/>, which tells the server from another one at its address, goes out without it.
/// </summary>
internal sealed class PlexToken : DelegatingHandler
{
    #region Static fields

    /// <summary>
    /// How long after a token was asked to <c>plex.tv</c> the next one is
    /// </summary>
    private static readonly TimeSpan s_renewInterval = TimeSpan.FromMinutes(1);

    #endregion

    #region Fields

    /// <summary>
    /// The interface of <c>plex.tv</c>, with the token of the account
    /// </summary>
    private readonly PlexTv _plexTv;

    /// <summary>
    /// The id of the server
    /// </summary>
    private readonly string _serverId;

    /// <summary>
    /// Takes each new token; <see langword="null"/> when nobody keeps it
    /// </summary>
    private readonly Action<string>? _renewed;

    /// <summary>
    /// Lets a request at a time ask a new token
    /// </summary>
    private readonly SemaphoreSlim _renewing = new SemaphoreSlim(1);

    /// <summary>
    /// The token of the server
    /// </summary>
    private volatile string _token;

    /// <summary>
    /// When a new token was last asked, in <see cref="Environment.TickCount64"/>; <see langword="null"/> for never
    /// </summary>
    private long? _asked;

    /// <summary>
    /// Why <c>plex.tv</c> did not answer the last time a new token was asked; <see langword="null"/> when it did
    /// </summary>
    private Exception? _unanswered;

    #endregion

    #region Constructor

    /// <summary>
    /// Puts the token of <paramref name="login"/> in the requests to a server
    /// </summary>
    /// <param name="plexTv">The addresses of <c>plex.tv</c></param>
    /// <param name="server">The server</param>
    /// <param name="login">The access to it</param>
    /// <param name="renewed">Takes each new token; <see langword="null"/> when nobody keeps it</param>
    public PlexToken(PlexTvAddresses plexTv, PlexServer server, PlexLogin login, Action<string>? renewed)
    {
        this._renewed = renewed;
        this._plexTv = new PlexTv(plexTv, server.ClientId, login.AccountToken);
        this._serverId = server.Id;
        this._token = login.ServerToken;
    }

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri!.AbsolutePath.EndsWith($"/{PlexClient.Identity}", StringComparison.Ordinal))
            return await base.SendAsync(request, cancellationToken);

        string token = this._token;
        request.Headers.Add(PlexHttp.TokenHeader, token);
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized
            || !await this.RenewAsync(token, cancellationToken))
            return response;

        response.Dispose();
        request.Headers.Remove(PlexHttp.TokenHeader);
        request.Headers.Add(PlexHttp.TokenHeader, this._token);
        return await base.SendAsync(request, cancellationToken);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            this._plexTv.Dispose();
            this._renewing.Dispose();
        }
        base.Dispose(disposing);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// Asks <c>plex.tv</c> for the token of the server in place of a refused one, unless another request just did
    /// </summary>
    /// <param name="refused">The refused token</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>Whether there is another token</returns>
    /// <exception cref="HttpRequestException"><c>plex.tv</c> does not answer</exception>
    private async Task<bool> RenewAsync(string refused, CancellationToken cancellationToken)
    {
        await this._renewing.WaitAsync(cancellationToken);
        try
        {
            if (this._token == refused
                && (this._asked is not long asked
                    || Environment.TickCount64 - asked >= s_renewInterval.TotalMilliseconds))
            {
                this._asked = Environment.TickCount64;
                this._unanswered = await this.AskAsync(refused, cancellationToken);
            }
            if (this._token == refused && this._unanswered is not null)
                throw new HttpRequestException("plex.tv does not answer for a new token", this._unanswered);

            return this._token != refused;
        }
        finally
        {
            this._renewing.Release();
        }
    }

    /// <summary>
    /// Takes the token of the server from <c>plex.tv</c>
    /// </summary>
    /// <param name="refused">The refused token, which stays when the account has no other</param>
    /// <param name="cancellationToken">Stops the request</param>
    /// <returns>Why <c>plex.tv</c> did not answer; <see langword="null"/> when it did, also refusing the account</returns>
    private async Task<Exception?> AskAsync(string refused, CancellationToken cancellationToken)
    {
        try
        {
            this._token = await this._plexTv.GetServerTokenAsync(this._serverId, cancellationToken) ?? refused;
            if (this._token != refused)
                this._renewed?.Invoke(this._token);
            return null;
        }
        catch (Exception error)
        {
            if (cancellationToken.IsCancellationRequested || !ServerConnection.IsFailure(error))
                throw;

            return error is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } ? null : error;
        }
    }

    #endregion
}
