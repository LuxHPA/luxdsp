using LuxDsp.Engine;

namespace LuxDsp.Tests;

/// <summary>
/// The problem of a sox_ng2 that the dynamic loader cannot start, from what its <c>--version</c> run printed
/// </summary>
public sealed class SoxLoaderTests
{
    #region Public methods

    /// <summary>
    /// The glibc loader names the missing library before "cannot open shared object file"
    /// </summary>
    [Fact]
    public void LinuxNamesTheLibrary()
    {
        const string output = "/opt/luxdsp/sox_ng2: error while loading shared libraries: libasound.so.2: cannot open shared object file: No such file or directory\n";

        EngineProblem? problem = SoxEngine.MissingLibrary(new SoxEngine.UsageRun(output, 127));

        Assert.Equal("sox_missing_library", problem?.Code);
        Assert.Equal("libasound.so.2", problem?.Parameters?["library"]);
        Assert.Equal(output.Trim(), problem?.Detail);
    }

    /// <summary>
    /// The FreeBSD loader names the missing library in quotes
    /// </summary>
    [Fact]
    public void FreeBsdNamesTheLibrary()
    {
        const string output = "ld-elf.so.1: Shared object \"libmissing.so.2\" not found, required by \"sox_ng2\"\n";

        EngineProblem? problem = SoxEngine.MissingLibrary(new SoxEngine.UsageRun(output, 1));

        Assert.Equal("sox_missing_library", problem?.Code);
        Assert.Equal("libmissing.so.2", problem?.Parameters?["library"]);
    }

    /// <summary>
    /// The macOS loader names the install name of the library, shown by its file name
    /// </summary>
    [Theory]
    [InlineData("dyld[57190]: Library not loaded: @rpath/libmissing.dylib\n  Referenced from: <EFBBFBD7-0EE4-3ECF-AFAD-E85DF9C4D266> /opt/luxdsp/sox_ng2\n  Reason: tried: '/opt/luxdsp/libmissing.dylib' (no such file)\n", "libmissing.dylib")]
    [InlineData("dyld[57198]: Library not loaded: /opt/nowhere/libabs.dylib\n  Referenced from: <00AFBEFF-3561-33CF-B3F9-3F05EE097AC1> /opt/luxdsp/sox_ng2\n  Reason: tried: '/opt/nowhere/libabs.dylib' (no such file)\n", "libabs.dylib")]
    public void MacOsNamesTheLibrary(string output, string library)
    {
        EngineProblem? problem = SoxEngine.MissingLibrary(new SoxEngine.UsageRun(output, 134));

        Assert.Equal("sox_missing_library", problem?.Code);
        Assert.Equal(library, problem?.Parameters?["library"]);
    }

    /// <summary>
    /// The Windows exit status <c>STATUS_DLL_NOT_FOUND</c> is a missing DLL without a name
    /// </summary>
    [Fact]
    public void WindowsDllNotFoundIsAMissingDll()
    {
        EngineProblem? problem = SoxEngine.MissingLibrary(new SoxEngine.UsageRun("", SoxEngine.DllNotFoundStatus));

        Assert.Equal("sox_missing_dll", problem?.Code);
        Assert.Null(problem?.Parameters);
    }

    /// <summary>
    /// Another executable, a glibc loader error other than a missing file, and another Windows status are no missing
    /// library
    /// </summary>
    [Theory]
    [InlineData("sox v14.4.2\n", 0)]
    [InlineData("/opt/luxdsp/sox_ng2: error while loading shared libraries: libasound.so.2: wrong ELF class: ELFCLASS32\n", 127)]
    [InlineData("", unchecked((int)0xC00004BC))]
    public void OtherFailuresAreNoMissingLibrary(string output, int exitCode)
    {
        Assert.Null(SoxEngine.MissingLibrary(new SoxEngine.UsageRun(output, exitCode)));
    }

    #endregion
}
