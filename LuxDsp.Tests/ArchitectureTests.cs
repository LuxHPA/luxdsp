// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Engine.Playback;
using LuxDsp.Sources.Queue;
using LuxDsp.Transports.Raat;
using LuxDsp.Transports.SlimProto;
using LuxHPA.Common.Converters;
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
        Assert.Equal(["LuxDsp.Sources"], ProjectReferences(typeof(SlimProtoTransport).Assembly, "LuxDsp."));
        Assert.Equal(["LuxDsp.Sources"], ProjectReferences(typeof(RaatTransport).Assembly, "LuxDsp."));
    }

    /// <summary>
    /// The queue references the control and the sources, and no transport
    /// </summary>
    [Fact]
    public void TheQueueSeesNoTransport()
    {
        Assert.Equal(["LuxDsp.Control", "LuxDsp.Sources"], ProjectReferences(typeof(QueueControl).Assembly, "LuxDsp."));
    }

    /// <summary>
    /// The engine does not reference the control
    /// </summary>
    [Fact]
    public void TheEngineDoesNotSeeTheControl()
    {
        Assert.DoesNotContain("LuxDsp.Control", ProjectReferences(typeof(PlaybackService).Assembly, "LuxDsp."));
    }

    /// <summary>
    /// The common library references no LuxDSP or LuxHPA project
    /// </summary>
    [Fact]
    public void CommonReferencesNoProject()
    {
        Assembly common = typeof(ShortestDoubleConverter).Assembly;
        Assert.Empty(ProjectReferences(common, "LuxDsp."));
        Assert.Empty(ProjectReferences(common, "LuxHPA."));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The projects <paramref name="assembly"/> references whose name starts with <paramref name="prefix"/>
    /// </summary>
    /// <param name="assembly">The assembly of a project</param>
    /// <param name="prefix">The start of the names of the projects</param>
    /// <returns>The names of the projects, in ordinal order</returns>
    private static List<string> ProjectReferences(Assembly assembly, string prefix)
    {
        List<string> references = new List<string>();
        foreach (AssemblyName reference in assembly.GetReferencedAssemblies())
        {
            if (reference.Name is not null && reference.Name.StartsWith(prefix, StringComparison.Ordinal))
                references.Add(reference.Name);
        }

        references.Sort(StringComparer.Ordinal);
        return references;
    }

    #endregion
}
