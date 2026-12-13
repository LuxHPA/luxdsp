using LuxDsp.Engine.Playback;
using LuxDsp.Transports.SlimProto;
using System.Reflection;

namespace LuxDsp.Tests;

/// <summary>
/// What each project may see of the others
/// </summary>
public sealed class ArchitectureTests
{
    #region Public methods

    /// <summary>
    /// The transports reference no LuxDSP project but the sources
    /// </summary>
    [Fact]
    public void TheTransportsSeeOnlyTheSources()
    {
        Assert.Equal(["LuxDsp.Sources"], LuxDspReferences(typeof(SlimProtoTransport).Assembly));
    }

    /// <summary>
    /// The engine does not reference the control
    /// </summary>
    [Fact]
    public void TheEngineDoesNotSeeTheControl()
    {
        Assert.DoesNotContain("LuxDsp.Control", LuxDspReferences(typeof(PlaybackService).Assembly));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The LuxDSP projects <paramref name="assembly"/> references
    /// </summary>
    /// <param name="assembly">The assembly of a project</param>
    /// <returns>The names of the projects, in ordinal order</returns>
    private static List<string> LuxDspReferences(Assembly assembly)
    {
        List<string> references = new List<string>();
        foreach (AssemblyName reference in assembly.GetReferencedAssemblies())
        {
            if (reference.Name is not null && reference.Name.StartsWith("LuxDsp.", StringComparison.Ordinal))
                references.Add(reference.Name);
        }

        references.Sort(StringComparer.Ordinal);
        return references;
    }

    #endregion
}
