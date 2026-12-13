using LuxDsp.Server.Data;
using LuxDsp.Sources;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace LuxDsp.Server.Settings;

/// <summary>
/// The JSON of the stored runtime settings: the options of <see cref="StoreJsonContext"/>, with the settings of each
/// registered source and of each transport it takes told apart by their kind. The settings types live in the projects
/// of the sources, so the polymorphism is composed here from the providers, and their types are read by reflection
/// </summary>
public static class SettingsJson
{
    #region Constants

    /// <summary>
    /// The member that names the kind of the settings of a source and of a transport
    /// </summary>
    private const string KindMember = "kind";

    #endregion

    #region Public methods

    /// <summary>
    /// The JSON of the runtime settings for the sources of <paramref name="providers"/>
    /// </summary>
    /// <param name="providers">The providers of the registered sources</param>
    /// <returns>The JSON of the runtime settings</returns>
    public static JsonTypeInfo<RuntimeSettings> For(IEnumerable<ISourceProvider> providers)
    {
        List<ISourceProvider> registered = [.. providers];
        List<TransportKind> transports = [.. registered.SelectMany(provider => provider.Transports).DistinctBy(transport => transport.Kind)];
        JsonSerializerOptions options = new JsonSerializerOptions(StoreJsonContext.Relaxed.Options)
        {
            TypeInfoResolver = JsonTypeInfoResolver
                .Combine(StoreJsonContext.Default, new DefaultJsonTypeInfoResolver())
                .WithAddedModifier(info =>
                {
                    if (info.Type == typeof(SourceSettings))
                    {
                        info.PolymorphismOptions = Kinds(registered.Select(provider => new JsonDerivedType(provider.SettingsType, provider.Kind)));
                    }
                    else if (info.Type == typeof(TransportSettings))
                    {
                        info.PolymorphismOptions = Kinds(transports.Select(transport => new JsonDerivedType(transport.SettingsType, transport.Kind)));
                    }
                }),
        };

        return (JsonTypeInfo<RuntimeSettings>)options.GetTypeInfo(typeof(RuntimeSettings));
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The settings types of <paramref name="derived"/>, told apart by the member <c>kind</c>; a kind not among them
    /// is refused
    /// </summary>
    /// <param name="derived">The settings types with their kinds</param>
    /// <returns>The polymorphism of the base settings type</returns>
    private static JsonPolymorphismOptions Kinds(IEnumerable<JsonDerivedType> derived)
    {
        JsonPolymorphismOptions options = new JsonPolymorphismOptions { TypeDiscriminatorPropertyName = KindMember };
        foreach (JsonDerivedType type in derived)
            options.DerivedTypes.Add(type);
        return options;
    }

    #endregion
}
