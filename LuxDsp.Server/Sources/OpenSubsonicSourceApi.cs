// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Control;
using LuxDsp.Sources;
using LuxDsp.Sources.OpenSubsonic;
using LuxHPA.Api.Json;
using System.Text.Json.Serialization.Metadata;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// An OpenSubsonic server between the server and the API: the password stays in the server, and goes only to the
/// address it was saved for
/// </summary>
/// <param name="providers">The providers of the registered sources</param>
public sealed class OpenSubsonicSourceApi(IEnumerable<ISourceProvider> providers)
    : MusicServerSourceApi<OpenSubsonicSourceSettings, M.SourceUpdate.OpenSubsonic>(providers)
{
    #region Public methods

    /// <inheritdoc/>
    public override M.SourceSettings ToModel(SourceSettings settings)
    {
        OpenSubsonicSourceSettings server = (OpenSubsonicSourceSettings)settings;

        return new M.SourceSettings.OpenSubsonic(
            server.Address.OriginalString,
            server.Credentials.Username,
            server.AcceptedCertificate,
            ToModels(server.MusicFolders));
    }

    /// <inheritdoc/>
    public override SourceSettings ToDomain(M.SourceUpdate update, SourceSettings? stored)
    {
        M.SourceUpdate.OpenSubsonic server = (M.SourceUpdate.OpenSubsonic)update;
        Uri address = ParseAddress(server.Address);
        OpenSubsonicSourceSettings? same = stored as OpenSubsonicSourceSettings;
        if (same is not null && this.Address(same) != AddressOf(address))
            same = null;
        return new OpenSubsonicSourceSettings(
            address,
            server.Credentials.ToDomain(same?.Credentials),
            server.AcceptedCertificate,
            ToFolders(server.Libraries));
    }

    /// <inheritdoc/>
    public override string Address(SourceSettings settings) =>
        AddressOf(((OpenSubsonicSourceSettings)settings).Address);

    #endregion

    #region Protected methods

    /// <inheritdoc/>
    protected override Task<IReadOnlyList<MusicFolder>> ReadMusicFoldersAsync(
        OpenSubsonicSourceSettings settings, CancellationToken cancellationToken) =>
        OpenSubsonicSourceProvider.ReadMusicFoldersAsync(settings, cancellationToken);

    /// <inheritdoc/>
    protected override string? AcceptedCertificate(OpenSubsonicSourceSettings settings) => settings.AcceptedCertificate;

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override string Kind => OpenSubsonicSourceProvider.SourceKind;

    /// <inheritdoc/>
    protected override JsonTypeInfo<M.SourceUpdate.OpenSubsonic> UpdateJson =>
        ApiJsonContext.Relaxed.SourceUpdateOpenSubsonic;

    #endregion
}
