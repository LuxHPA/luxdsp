using LuxDsp.Server.Settings;
using LuxDsp.Server.Sources;
using LuxDsp.Sources.Lms;
using LuxDsp.Sources.Roon;
using LuxDsp.Transports.SlimProto;
using M = LuxHPA.Api;

namespace LuxDsp.Server.Tests;

/// <summary>
/// LMS between the server and the API: the password of its control stays in the server
/// </summary>
public sealed class LmsSourceApiTests
{
    #region Public methods

    /// <summary>
    /// The API sees the control and its user, never the password; without a control or a user it sees none
    /// </summary>
    [Fact]
    public void TheModelHasTheUserWithoutThePassword()
    {
        LmsSourceApi api = new LmsSourceApi();

        Assert.Equal(
            new M.SourceSettings.Lms("lms.local", new M.TransportSettings.SlimProto(3483), new M.LmsControl(9000, new M.LmsUser("user"))),
            api.ToModel(new LmsSourceSettings("lms.local", new SlimProtoSettings(3483), new LmsControlSettings(9000, new Credentials("user", "secret")))));
        Assert.Equal(
            new M.SourceSettings.Lms("lms.local", new M.TransportSettings.SlimProto(3483), new M.LmsControl(9000, null)),
            api.ToModel(new LmsSourceSettings("lms.local", new SlimProtoSettings(3483), new LmsControlSettings(9000, null))));
        Assert.Equal(
            new M.SourceSettings.Lms("lms.local", new M.TransportSettings.SlimProto(3484), null),
            api.ToModel(new LmsSourceSettings("lms.local", new SlimProtoSettings(3484), null)));
    }

    /// <summary>
    /// A save with a password stores it; a save without one keeps the stored password of the same user only
    /// </summary>
    [Fact]
    public void ASaveWithoutAPasswordKeepsTheStoredOneOfTheSameUser()
    {
        LmsSourceApi api = new LmsSourceApi();
        LmsSourceSettings stored = new LmsSourceSettings("lms.local", new SlimProtoSettings(3483), new LmsControlSettings(9000, new Credentials("user", "secret")));

        Assert.Equal(
            new LmsSourceSettings("lms.local", new SlimProtoSettings(3483), new LmsControlSettings(9000, new Credentials("other", "new"))),
            api.ToDomain(Update(new M.CredentialsUpdate("other", "new")), stored));
        Assert.Equal(stored, api.ToDomain(Update(new M.CredentialsUpdate("user")), stored));
        Assert.Equal(
            new LmsSourceSettings("lms.local", new SlimProtoSettings(3483), new LmsControlSettings(9000, null)),
            api.ToDomain(Update(null), stored));
        Assert.False(Assert.Throws<SettingsUpdateException>(() => api.ToDomain(Update(new M.CredentialsUpdate("other")), stored)).Conflict);
        Assert.Throws<SettingsUpdateException>(() => api.ToDomain(
            Update(new M.CredentialsUpdate("user")),
            new LmsSourceSettings("lms.local", new SlimProtoSettings(3483), new LmsControlSettings(9000, null))));
        Assert.Throws<SettingsUpdateException>(() => api.ToDomain(
            Update(new M.CredentialsUpdate("user")),
            new RoonSourceSettings("roon.local", new SlimProtoSettings(3483), null)));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// A save of LMS with a control whose credentials are <paramref name="credentials"/>
    /// </summary>
    /// <param name="credentials">The credentials of the save, or <see langword="null"/> for none</param>
    /// <returns>The save</returns>
    private static M.SourceUpdate.Lms Update(M.CredentialsUpdate? credentials) =>
        new M.SourceUpdate.Lms("lms.local", new M.TransportSettings.SlimProto(3483), new M.LmsControlUpdate(9000, credentials));

    #endregion
}
