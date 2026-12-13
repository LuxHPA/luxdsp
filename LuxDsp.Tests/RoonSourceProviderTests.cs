using Microsoft.Extensions.Logging.Abstractions;
using LuxDsp.Sources;
using LuxDsp.Sources.Roon;
using LuxDsp.Transports.SlimProto;

namespace LuxDsp.Tests;

/// <summary>
/// The settings the provider of Roon accepts
/// </summary>
public sealed class RoonSourceProviderTests
{
    #region Public methods

    /// <summary>
    /// The settings and the problem the provider finds in them, none for valid settings
    /// </summary>
    public static TheoryData<RoonSourceSettings, string?> Settings => new TheoryData<RoonSourceSettings, string?>
    {
        { new RoonSourceSettings("192.168.1.20", new SlimProtoSettings(3483), new RoonControlSettings("0a1b")), null },
        { new RoonSourceSettings("roon.local", new SlimProtoSettings(3483), null), null },
        { new RoonSourceSettings("not a host", new SlimProtoSettings(3483), null), "source.host must be a host name or an IP address" },
        { new RoonSourceSettings("roon.local", new SlimProtoSettings(0), null), "source.transport.port must be 1..65535" },
        {
            new RoonSourceSettings("roon.local", new SlimProtoSettings(3483), new RoonControlSettings("")),
            "source.control.profile_id must be the hexadecimal id of a Roon profile"
        },
        {
            new RoonSourceSettings("roon.local", new SlimProtoSettings(3483), new RoonControlSettings("abc")),
            "source.control.profile_id must be the hexadecimal id of a Roon profile"
        },
        {
            new RoonSourceSettings("roon.local", new SlimProtoSettings(3483), new RoonControlSettings("0g")),
            "source.control.profile_id must be the hexadecimal id of a Roon profile"
        },
        { new RoonSourceSettings("roon.local", new OtherTransport(), null), "Roon does not take the transport other" },
    };

    /// <summary>
    /// The problem of the settings is the first check that fails
    /// </summary>
    /// <param name="settings">The settings</param>
    /// <param name="problem">The problem, <see langword="null"/> for valid settings</param>
    [Theory]
    [MemberData(nameof(Settings))]
    public void TheProblemOfTheSettingsIsTheFirstThatFails(RoonSourceSettings settings, string? problem)
    {
        Assert.Equal(problem, Provider().Problem(settings));
    }

    /// <summary>
    /// The settings of a source that is not Roon are refused
    /// </summary>
    [Fact]
    public void TheSettingsOfAnotherSourceAreRefused()
    {
        Assert.Equal("Roon does not take the settings of other", Provider().Problem(new OtherSource()));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The provider, which the checks never start
    /// </summary>
    /// <returns>The provider</returns>
    private static RoonSourceProvider Provider() => new RoonSourceProvider(new SlimProtoTransport(NullLogger.Instance), new NoDevices(), NullLogger.Instance);

    #endregion

    #region Nested types

    /// <summary>
    /// Records of the devices the checks never read
    /// </summary>
    private sealed class NoDevices : IRoonDeviceRecords
    {
        /// <inheritdoc/>
        public Task<IReadOnlySet<string>> SetUpAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());

        /// <inheritdoc/>
        public Task MarkSetUpAsync(string playerId, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>
    /// A transport Roon does not declare
    /// </summary>
    private sealed record OtherTransport : TransportSettings
    {
        /// <inheritdoc/>
        public override string Kind => "other";
    }

    /// <summary>
    /// The settings of a source that is not Roon
    /// </summary>
    private sealed record OtherSource : SourceSettings
    {
        /// <inheritdoc/>
        public override string Kind => "other";
    }

    #endregion
}
