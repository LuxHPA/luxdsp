using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Transports.SlimProto;
using LuxHPA.Protocol;

namespace LuxDsp.Sources.Lms.Tests;

/// <summary>
/// The settings the provider of LMS accepts
/// </summary>
public sealed class LmsSourceProviderTests
{
    #region Public methods

    /// <summary>
    /// The provider reports the first check that the settings fail, none for valid settings
    /// </summary>
    /// <param name="settings">The settings</param>
    /// <param name="problem">The problem expected</param>
    [Theory]
    [MemberData(nameof(Settings))]
    public void TheProblemOfTheSettingsIsTheFirstThatFails(LmsSourceSettings settings, string? problem)
    {
        LmsSourceProvider provider = new LmsSourceProvider(new SlimProtoTransport(NullLogger.Instance), new MemoryRadioSources(), NullLogger.Instance);

        Assert.Equal(problem, provider.Problem(settings));
    }

    /// <summary>
    /// The provider refuses the settings of a source that is not LMS
    /// </summary>
    [Fact]
    public void TheSettingsOfAnotherSourceAreRefused()
    {
        LmsSourceProvider provider = new LmsSourceProvider(new SlimProtoTransport(NullLogger.Instance), new MemoryRadioSources(), NullLogger.Instance);

        Assert.Equal("LMS does not take the settings of other", provider.Problem(new OtherSource()));
    }

    /// <summary>
    /// Credentials hold when both are 1 to <see cref="ProtocolLimits.MaxInfoText"/> bytes without control characters
    /// and the user name has no <c>:</c>
    /// </summary>
    /// <param name="credentials">The credentials</param>
    /// <param name="valid">Whether they hold</param>
    [Theory]
    [MemberData(nameof(CredentialsCases))]
    public void CredentialsHoldWithinTheirBounds(Credentials credentials, bool valid)
    {
        string? problem = credentials.Problem();

        if (valid)
        {
            Assert.Null(problem);
        }
        else
        {
            Assert.Equal(
                $"LMS username and password must be 1 to {ProtocolLimits.MaxInfoText} bytes without control characters, and the username without ':'",
                problem);
        }
    }

    #endregion

    #region Properties

    /// <summary>
    /// The credentials and whether they hold
    /// </summary>
    public static TheoryData<Credentials, bool> CredentialsCases => new TheoryData<Credentials, bool>
    {
        { new Credentials("user", "secret"), true },
        { new Credentials("user", "se:cret"), true },
        { new Credentials(new string('u', ProtocolLimits.MaxInfoText), new string('p', ProtocolLimits.MaxInfoText)), true },
        { new Credentials("", "secret"), false },
        { new Credentials("user", ""), false },
        { new Credentials(new string('u', ProtocolLimits.MaxInfoText + 1), "secret"), false },
        { new Credentials("user", new string('p', ProtocolLimits.MaxInfoText + 1)), false },
        { new Credentials(new string('à', ProtocolLimits.MaxInfoText / 2 + 1), "secret"), false },
        { new Credentials("us\ter", "secret"), false },
        { new Credentials("user", "sec\nret"), false },
        { new Credentials("us:er", "secret"), false },
    };

    /// <summary>
    /// The settings and the problem the provider finds in them, none for valid settings
    /// </summary>
    public static TheoryData<LmsSourceSettings, string?> Settings => new TheoryData<LmsSourceSettings, string?>
    {
        { new LmsSourceSettings("192.168.1.10", new SlimProtoSettings(3483), new LmsControlSettings(9000, null)), null },
        { new LmsSourceSettings("lms.local", new SlimProtoSettings(3483), null), null },
        {
            new LmsSourceSettings("lms.local", new SlimProtoSettings(3483), new LmsControlSettings(9000, new Credentials("user", "secret"))),
            null
        },
        { new LmsSourceSettings("not a host", new SlimProtoSettings(3483), null), "source.host must be a host name or an IP address" },
        { new LmsSourceSettings("lms.local", new SlimProtoSettings(0), null), "source.transport.port must be 1..65535" },
        { new LmsSourceSettings("lms.local", new SlimProtoSettings(3483), new LmsControlSettings(0, null)), "source.control.port must be 1..65535" },
        {
            new LmsSourceSettings("lms.local", new SlimProtoSettings(3483), new LmsControlSettings(9000, new Credentials("us:er", "secret"))),
            new Credentials("us:er", "secret").Problem()
        },
        { new LmsSourceSettings("lms.local", new OtherTransport(), null), "LMS does not take the transport other" },
    };

    #endregion

    #region Nested types

    /// <summary>
    /// A transport LMS does not declare
    /// </summary>
    private sealed record OtherTransport : TransportSettings
    {
        /// <inheritdoc/>
        public override string Kind => "other";
    }

    /// <summary>
    /// The settings of a source that is not LMS
    /// </summary>
    private sealed record OtherSource : SourceSettings
    {
        /// <inheritdoc/>
        public override string Kind => "other";
    }

    #endregion
}
