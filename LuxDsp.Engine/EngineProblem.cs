using System.Globalization;

namespace LuxDsp.Engine;

/// <summary>
/// A problem the verification of an engine found: the code the clients show in their own words, the values of its
/// text, and the detail the tool printed, which only the log of the server shows
/// </summary>
/// <param name="Code">The code of the problem</param>
/// <param name="Params">The values of the text by name, written in the invariant culture; <see langword="null"/> without values</param>
/// <param name="Detail">What the tool printed, for the log; <see langword="null"/> when it printed nothing</param>
public sealed record EngineProblem(string Code, IReadOnlyDictionary<string, string>? Params, string? Detail)
{
    #region Public methods

    /// <summary>
    /// A problem with the values of its text
    /// </summary>
    /// <param name="code">The code of the problem</param>
    /// <param name="parameters">The values of the text</param>
    /// <returns>The problem, without detail</returns>
    public static EngineProblem Of(string code, params ErrorParameter[] parameters) =>
        new EngineProblem(
            code,
            parameters.Length == 0 ? null : parameters.ToDictionary(parameter => parameter.Name, parameter => Convert.ToString(parameter.Value, CultureInfo.InvariantCulture) ?? string.Empty),
            null);

    /// <summary>
    /// The problem as the log shows it: the code, the values and the detail
    /// </summary>
    /// <returns>The line of the log</returns>
    public override string ToString()
    {
        List<string> words = new List<string> { this.Code };
        if (this.Params is not null)
        {
            foreach (KeyValuePair<string, string> pair in this.Params)
                words.Add($"{pair.Key}={pair.Value}");
        }
        if (this.Detail is not null)
            words.Add($"detail={this.Detail}");
        return string.Join(' ', words);
    }

    #endregion
}
