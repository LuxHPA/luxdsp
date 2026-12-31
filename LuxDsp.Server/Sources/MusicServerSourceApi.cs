// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxDsp.Server.Settings;
using LuxDsp.Sources;
using LuxHPA.Api.Json;
using LuxHPA.Common.BaseModels;
using System.Text.Json.Serialization.Metadata;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// A music server LuxDSP plays the files of, between the server and the API: the read of its music libraries lets the
/// user choose among them, and a request that fails tells the certificate to accept
/// </summary>
/// <typeparam name="TSettings">The settings of the source</typeparam>
/// <typeparam name="TUpdate">The source in a save</typeparam>
public abstract class MusicServerSourceApi<TSettings, TUpdate> : ISourceApi
    where TSettings : SourceSettings
    where TUpdate : M.SourceUpdate.MusicServer
{
    #region Fields

    /// <summary>
    /// The provider, which tells the settings that are not valid
    /// </summary>
    private readonly ISourceProvider _provider;

    #endregion

    #region Constructor

    /// <summary>
    /// Creates the source
    /// </summary>
    /// <param name="providers">The providers of the registered sources</param>
    protected MusicServerSourceApi(IEnumerable<ISourceProvider> providers)
    {
        this._provider = providers.Single(provider => provider.Kind == this.Kind);
    }

    #endregion

    #region Public methods

    /// <inheritdoc/>
    public abstract M.SourceSettings ToModel(SourceSettings settings);

    /// <inheritdoc/>
    public abstract SourceSettings ToDomain(M.SourceUpdate update, SourceSettings? stored);

    /// <inheritdoc/>
    public abstract string Address(SourceSettings settings);

    /// <inheritdoc/>
    public virtual void Map(RouteGroupBuilder session)
    {
        // The music libraries of a server, saved or not, to choose the ones to show from
        session.MapPost($"/settings/{this.Kind}-libraries", async (HttpContext http, SettingsStore settings) =>
        {
            TUpdate update = await ApiJson.ReadAsync(http, this.UpdateJson);
            TSettings server = (TSettings)this.ToDomain(update, settings.Current.Source);
            Check(this._provider.Problem(server));
            IReadOnlyList<MusicFolder> folders = await AskAsync(
                this.AcceptedCertificate(server), () => this.ReadMusicFoldersAsync(server, http.RequestAborted));
            return TypedResults.Json(ToModels(folders), ApiJsonContext.Relaxed.ListMusicLibrary);
        });
    }

    #endregion

    #region Protected methods

    /// <summary>
    /// Reads the music libraries of a server
    /// </summary>
    /// <param name="settings">The settings of the server</param>
    /// <param name="cancellationToken">Cancels the reading</param>
    /// <returns>The libraries the user has access to</returns>
    /// <exception cref="ControlException">The failures of <see cref="ServerCalls.AskAsync"/></exception>
    protected abstract Task<IReadOnlyList<MusicFolder>> ReadMusicFoldersAsync(
        TSettings settings, CancellationToken cancellationToken);

    /// <summary>
    /// The certificate accepted for a server
    /// </summary>
    /// <param name="settings">The settings of the server</param>
    /// <returns>Its fingerprint; <see langword="null"/> for none</returns>
    protected abstract string? AcceptedCertificate(TSettings settings);

    /// <summary>
    /// Asks a server something, its failures as those of the API
    /// </summary>
    /// <typeparam name="T">The answer</typeparam>
    /// <param name="acceptedCertificate">
    /// The fingerprint of the certificate accepted for the server; <see langword="null"/> for none
    /// </param>
    /// <param name="ask">The requests, whose failures are those of <see cref="ServerCalls.AskAsync"/></param>
    /// <returns>The answer</returns>
    /// <exception cref="ApiError">
    /// The server failed, with the code of the failure and the <c>certificate</c> it refused, whose <c>reason</c> is
    /// <c>changed</c> when another one was accepted
    /// </exception>
    protected static async Task<T> AskAsync<T>(string? acceptedCertificate, Func<Task<T>> ask)
    {
        try
        {
            return await ask();
        }
        catch (ControlException error)
        {
            List<ErrorParameter> parameters = new List<ErrorParameter>();
            if (error.GetBaseException() is CertificateRefusedException refused)
            {
                parameters.Add(new ErrorParameter("certificate", refused.Fingerprint));
                if (acceptedCertificate is not null)
                    parameters.Add(new ErrorParameter("reason", "changed"));
            }
            throw ApiError.Unprocessable(error.Message, [.. parameters]);
        }
    }

    /// <summary>
    /// Saves the source a login gave, over the settings in force
    /// </summary>
    /// <param name="source">The source</param>
    /// <param name="settings">The stored settings</param>
    /// <param name="sources">The sources, which map the settings of their kind</param>
    /// <param name="logger">The log of the saves</param>
    /// <returns>The settings saved, as the API shows them</returns>
    /// <exception cref="SettingsUpdateException">The settings are not valid</exception>
    protected static async Task<M.RuntimeSettings> SaveAsync(
        TSettings source,
        SettingsStore settings,
        SourceApis sources,
        ILogger<SettingsStore> logger) =>
        ControlEndpoints.Saved(
            await settings.UpdateAsync(current => current with { Source = source }), sources, logger);

    /// <summary>
    /// Refuses settings that are not valid
    /// </summary>
    /// <param name="problem">Why they are not; <see langword="null"/> when they are</param>
    /// <exception cref="SettingsUpdateException">The settings are not valid</exception>
    protected static void Check(string? problem)
    {
        if (problem is not null)
            throw new SettingsUpdateException(problem, false);
    }

    /// <summary>
    /// The address of a server
    /// </summary>
    /// <param name="text">The text of the address</param>
    /// <returns>The address</returns>
    /// <exception cref="SettingsUpdateException">The text is not an address</exception>
    protected static Uri ParseAddress(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out Uri? address)
            ? address
            : throw new SettingsUpdateException("source.address must be an address", false);

    /// <summary>
    /// What <see cref="Address"/> gives for an address, however its last slash is written: the paths of the server are
    /// under the same one
    /// </summary>
    /// <param name="address">The address</param>
    /// <returns>The address, which ends with a slash</returns>
    protected static string AddressOf(Uri address) => ServerAddress.Under(address, "").AbsoluteUri;

    /// <summary>
    /// The models of music libraries
    /// </summary>
    /// <param name="folders">The libraries</param>
    /// <returns>The models</returns>
    protected static List<M.MusicLibrary> ToModels(IReadOnlyList<MusicFolder> folders) =>
        [.. folders.Select(folder => new M.MusicLibrary(folder.Id, folder.Name))];

    /// <summary>
    /// The music libraries of a save
    /// </summary>
    /// <param name="libraries">The models</param>
    /// <returns>The libraries</returns>
    protected static IReadOnlyList<MusicFolder> ToFolders(IReadOnlyList<M.MusicLibrary> libraries) =>
        [.. libraries.Select(library => new MusicFolder(library.Id, library.Name))];

    #endregion

    #region Properties

    /// <inheritdoc/>
    public abstract string Kind { get; }

    /// <summary>
    /// The JSON of the source in a save
    /// </summary>
    protected abstract JsonTypeInfo<TUpdate> UpdateJson { get; }

    #endregion
}
