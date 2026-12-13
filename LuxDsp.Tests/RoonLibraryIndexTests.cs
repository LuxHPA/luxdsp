using LuxDsp.Control;
using LuxDsp.Sources.Roon;

namespace LuxDsp.Tests;

/// <summary>
/// Where each initial letter starts in a list of the library of Roon, from the first characters the Core gives
/// </summary>
public sealed class RoonLibraryIndexTests
{
    #region Public methods

    /// <summary>
    /// Each letter starts where the Core finds it, and <c>#</c> starts the items before the first letter
    /// </summary>
    /// <returns>A task that completes once the test is done</returns>
    [Fact]
    public async Task LettersStartWhereTheCoreFindsThemAndTheItemsBeforeAStartHash()
    {
        // As the albums of the Core: signs and digits, the letters, then an ellipsis and kana after the letters
        char[] characters = ['#', '1', 'a', 'v', 'w', 'x', '…', 'オ'];
        Dictionary<char, int> starts = new Dictionary<char, int> { ['a'] = 26, ['v'] = 1381, ['w'] = 1411, ['x'] = 1453 };

        Assert.Equal(
            new IndexLetter[] { new IndexLetter('#', 0), new IndexLetter('A', 26), new IndexLetter('V', 1381), new IndexLetter('W', 1411), new IndexLetter('X', 1453) },
            await RoonPlayerControl.IndexOfAsync(characters, character => Task.FromResult(starts[character])));
    }

    /// <summary>
    /// A list that starts with a letter has no <c>#</c>
    /// </summary>
    /// <returns>A task that completes once the test is done</returns>
    [Fact]
    public async Task AListStartingWithALetterHasNoHash()
    {
        Dictionary<char, int> starts = new Dictionary<char, int> { ['a'] = 0, ['c'] = 5 };

        Assert.Equal(
            new IndexLetter[] { new IndexLetter('A', 0), new IndexLetter('C', 5) },
            await RoonPlayerControl.IndexOfAsync(['a', 'c'], character => Task.FromResult(starts[character])));
    }

    /// <summary>
    /// A list without letters has no index, and looks up no start
    /// </summary>
    /// <returns>A task that completes once the test is done</returns>
    [Fact]
    public async Task AListWithoutLettersHasNone()
    {
        Assert.Empty(await RoonPlayerControl.IndexOfAsync(['1', 'ア'], character => throw new InvalidOperationException("No letter is looked up")));
    }

    #endregion
}
