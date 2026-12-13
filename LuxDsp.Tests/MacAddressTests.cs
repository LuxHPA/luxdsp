using LuxDsp.Sources;

namespace LuxDsp.Tests;

/// <summary>
/// The MAC address of a player
/// </summary>
public sealed class MacAddressTests
{
    /// <summary>
    /// The text is the six bytes in lower-case hexadecimal, in order, separated by colons
    /// </summary>
    [Fact]
    public void TextIsLowerCaseHexadecimalSeparatedByColons()
    {
        MacAddress mac = new MacAddress([0x02, 0xAB, 0x00, 0x10, 0xFE, 0x01]);

        Assert.Equal("02:ab:00:10:fe:01", mac.ToString());
        Assert.Equal(new byte[] { 0x02, 0xAB, 0x00, 0x10, 0xFE, 0x01 }, mac.ToArray());
    }

    /// <summary>
    /// Two addresses of the same bytes are equal, and differ from one byte on
    /// </summary>
    [Fact]
    public void AddressesOfTheSameBytesAreEqual()
    {
        MacAddress mac = new MacAddress([0x02, 0, 0, 0, 0, 0x01]);

        Assert.Equal(mac, new MacAddress([0x02, 0, 0, 0, 0, 0x01]));
        Assert.Equal(mac.GetHashCode(), new MacAddress([0x02, 0, 0, 0, 0, 0x01]).GetHashCode());
        Assert.NotEqual(mac, new MacAddress([0x02, 0, 0, 0, 0, 0x02]));
        Assert.NotEqual(mac, new MacAddress([0x03, 0, 0, 0, 0, 0x01]));
    }

    /// <summary>
    /// An address takes six bytes, no more and no fewer
    /// </summary>
    [Fact]
    public void AnAddressTakesSixBytes()
    {
        Assert.Throws<ArgumentException>(() => new MacAddress([1, 2, 3, 4, 5]));
        Assert.Throws<ArgumentException>(() => new MacAddress([1, 2, 3, 4, 5, 6, 7]));
    }
}
