using Microsoft.Extensions.Logging;
using LuxDsp.Server.Logging;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The directives of <c>LUXDSP_LOG_LEVEL</c> and the levels they enable for each target
/// </summary>
public sealed class LogFilterTests
{
    #region Public methods

    /// <summary>
    /// A bare level is for the server: the .NET libraries keep their errors
    /// </summary>
    [Fact]
    public void ABareLevelLeavesTheLibrariesAtErrors()
    {
        LogFilter filter = LogFilter.Parse("info");

        Assert.True(filter.Enables("luxdsp::server", LogLevel.Information));
        Assert.False(filter.Enables("luxdsp::server", LogLevel.Debug));
        Assert.False(filter.Enables("microsoft::aspnetcore", LogLevel.Warning));
        Assert.True(filter.Enables("microsoft::aspnetcore", LogLevel.Error));
        Assert.False(filter.Enables("system::net", LogLevel.Information));
    }

    /// <summary>
    /// A directive that names a library takes the place of its default
    /// </summary>
    [Fact]
    public void ANamedLibraryKeepsItsOwnLevel()
    {
        LogFilter filter = LogFilter.Parse("info,microsoft=debug");

        Assert.True(filter.Enables("microsoft::aspnetcore", LogLevel.Debug));
        Assert.False(filter.Enables("system::net", LogLevel.Warning));
    }

    /// <summary>
    /// The longest matching target decides, without case
    /// </summary>
    [Fact]
    public void TheLongestTargetDecides()
    {
        LogFilter filter = LogFilter.Parse("LuxDsp=Warn, luxdsp::server=trace");

        Assert.True(filter.Enables("luxdsp::server::api", LogLevel.Trace));
        Assert.False(filter.Enables("luxdsp::engine", LogLevel.Information));
        Assert.True(filter.Enables("luxdsp::engine", LogLevel.Warning));
        Assert.False(filter.Enables("other", LogLevel.Critical));
    }

    /// <summary>
    /// A target without a level enables every level, and <c>off</c> none
    /// </summary>
    [Fact]
    public void ABareTargetEnablesEveryLevelAndOffNone()
    {
        LogFilter filter = LogFilter.Parse("luxdsp,luxdsp::noisy=off");

        Assert.True(filter.Enables("luxdsp::server", LogLevel.Trace));
        Assert.False(filter.Enables("luxdsp::noisy", LogLevel.Critical));
        Assert.False(filter.Enables("microsoft::aspnetcore", LogLevel.Critical));
    }

    /// <summary>
    /// Directives that cannot be read are ignored; with none left, only errors are logged
    /// </summary>
    [Fact]
    public void UnreadableDirectivesLeaveOnlyErrors()
    {
        LogFilter filter = LogFilter.Parse("luxdsp=loud, ,");

        Assert.True(filter.Enables("luxdsp::server", LogLevel.Error));
        Assert.False(filter.Enables("luxdsp::server", LogLevel.Warning));
        Assert.True(filter.Enables("microsoft::aspnetcore", LogLevel.Error));
        Assert.False(filter.Enables("microsoft::aspnetcore", LogLevel.Warning));
    }

    #endregion
}
