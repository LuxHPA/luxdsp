using LuxDsp.Engine.Media;
using LuxDsp.Engine.Pipeline;

namespace LuxDsp.Tests;

/// <summary>
/// The bit order reversal of LSB-first DSD output, against the byte table of the DSD reader
/// </summary>
public sealed class BitOrderTests
{
    #region Public methods

    /// <summary>
    /// Every byte value comes out as the table entry for it
    /// </summary>
    [Fact]
    public void ReversesEveryByteValue()
    {
        byte[] bytes = new byte[256];
        for (int value = 0; value < bytes.Length; value++)
            bytes[value] = (byte)value;
        Epoch.ReverseBitOrder(bytes);
        for (int value = 0; value < bytes.Length; value++)
            Assert.Equal(DsdReader.Reversed[value], bytes[value]);
    }

    /// <summary>
    /// Random bytes of <paramref name="length"/> come out as the table entries for them, on both sides of the sixteen-byte vector width
    /// </summary>
    /// <param name="length">Bytes of the buffer, also the seed of its content</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(65_535)]
    [InlineData(65_536)]
    public void MatchesTheTableAtEveryLength(int length)
    {
        byte[] bytes = new byte[length];
        new Random(length).NextBytes(bytes);
        byte[] expected = new byte[length];
        for (int index = 0; index < length; index++)
            expected[index] = DsdReader.Reversed[bytes[index]];
        Epoch.ReverseBitOrder(bytes);
        Assert.Equal(expected, bytes);
    }

    #endregion
}
