// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxDsp.Server.Api;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The enumerations of the server mapped by the names of their members
/// </summary>
public sealed class EnumModelsTests
{
    #region Public methods

    /// <summary>
    /// Every enumeration mapped anywhere in the server finds each of its members in the one it maps to
    /// </summary>
    [Fact]
    public void EveryMappedMemberHasItsNamesake()
    {
        List<(Type From, Type To)> pairs = MappedPairs();
        Assert.NotEmpty(pairs);

        Assert.Empty(pairs.SelectMany(pair => Enum.GetNames(pair.From)
            .Except(Enum.GetNames(pair.To))
            .Select(name => $"{pair.From.FullName}.{name} is not in {pair.To.FullName}")));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The enumerations of every use of <see cref="EnumModels.Map"/> compiled in the server
    /// </summary>
    /// <returns>The pairs</returns>
    private static List<(Type From, Type To)> MappedPairs()
    {
        MethodInfo map = typeof(EnumModels).GetMethod(nameof(EnumModels.Map))!;
        Module server = typeof(EnumModels).Module;
        using PEReader file = new PEReader(File.OpenRead(server.FullyQualifiedName));
        MetadataReader metadata = file.GetMetadataReader();
        List<(Type From, Type To)> pairs = [];
        for (int row = 1; row <= metadata.GetTableRowCount(TableIndex.MethodSpec); row++)
        {
            MethodSpecificationHandle use = MetadataTokens.MethodSpecificationHandle(row);
            if (metadata.GetMethodSpecification(use).Method != MetadataTokens.EntityHandle(map.MetadataToken))
                continue;
            Type[] mapped = server.ResolveMethod(MetadataTokens.GetToken(use))!.GetGenericArguments();
            pairs.Add((mapped[0], mapped[1]));
        }
        return pairs;
    }

    #endregion
}
