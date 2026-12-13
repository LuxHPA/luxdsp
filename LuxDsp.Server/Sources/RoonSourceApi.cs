using LuxDsp.Control;
using LuxDsp.Server.Api;
using LuxDsp.Server.Security;
using LuxDsp.Sources;
using LuxDsp.Sources.Roon;
using LuxHPA.Api.Json;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Sources;

/// <summary>
/// Roon between the server and the API, with the read of the profiles of a Core to choose the one of the control from
/// </summary>
public sealed class RoonSourceApi : ISourceApi
{
    #region Public methods

    /// <inheritdoc/>
    public M.SourceSettings ToModel(SourceSettings settings)
    {
        RoonSourceSettings roon = (RoonSourceSettings)settings;

        return new M.SourceSettings.Roon(
            roon.Host,
            roon.Transport.ToModel(),
            roon.Control is RoonControlSettings control ? new M.RoonControl(control.ProfileId) : null);
    }

    /// <inheritdoc/>
    public SourceSettings ToDomain(M.SourceUpdate update, SourceSettings? stored)
    {
        M.SourceUpdate.Roon roon = (M.SourceUpdate.Roon)update;

        return new RoonSourceSettings(
            roon.Host,
            roon.Transport.ToDomain(),
            roon.Control is M.RoonControl control ? new RoonControlSettings(control.ProfileId) : null);
    }

    /// <inheritdoc/>
    public string Host(SourceSettings settings) => ((RoonSourceSettings)settings).Host;

    /// <inheritdoc/>
    public void Map(RouteGroupBuilder session)
    {
        // The profiles of a Roon Core, saved or not, to choose the one of the control from; read from the home network
        // only, as the source is changed
        session.MapPost("/settings/roon-profiles", async (HttpContext http) =>
        {
            if (http.Origin() == RequestOrigin.Proxy)
                throw ApiError.Forbidden();
            M.RoonProfilesRequest request = await ApiJson.ReadAsync(http, ApiJsonContext.Relaxed.RoonProfilesRequest);
            if (Uri.CheckHostName(request.Host) == UriHostNameType.Unknown)
                throw ApiError.BadField("host");
            try
            {
                IReadOnlyList<RoonProfile> profiles = await RoonCore.ReadProfilesAsync(request.Host, http.RequestAborted);
                return TypedResults.Json(
                    profiles.Select(profile => new M.RoonProfile(profile.Id, profile.Name)).ToList(), ApiJsonContext.Relaxed.ListRoonProfile);
            }
            catch (ControlException)
            {
                throw ApiError.Unprocessable("roon_unreachable");
            }
        });
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public string Kind => RoonSourceProvider.SourceKind;

    #endregion
}
