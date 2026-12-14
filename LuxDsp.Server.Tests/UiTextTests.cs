using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using LuxDsp.Ui.Localization;
using LuxDsp.Ui.Services;
using LuxHPA.Api;
using System.Globalization;
using System.Net;

namespace LuxDsp.Server.Tests;

/// <summary>
/// The labels and error texts of the interface, in English with the invariant culture
/// </summary>
public sealed class UiTextTests
{
    #region Fields

    /// <summary>
    /// The texts of the interface
    /// </summary>
    private readonly IStringLocalizer<Strings> _localizer;

    /// <summary>
    /// The formats under test
    /// </summary>
    private readonly Formats _formats;

    #endregion

    #region Constructor

    /// <summary>
    /// Reads the English texts with the invariant culture
    /// </summary>
    public UiTextTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        ResourceManagerStringLocalizerFactory factory = new ResourceManagerStringLocalizerFactory(Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance);
        this._localizer = new StringLocalizer<Strings>(factory);
        this._formats = new Formats(this._localizer);
    }

    #endregion

    #region Public methods

    /// <summary>
    /// A set of rates is a range when it holds every family rate between its ends, a list otherwise
    /// </summary>
    /// <param name="rates">The rates, comma separated</param>
    /// <param name="expected">The label</param>
    [Theory]
    [InlineData("", "—")]
    [InlineData("48000", "48 kHz")]
    [InlineData("44100,48000", "44.1 · 48 kHz")]
    [InlineData("48000,44100,88200,96000,96000", "44.1–96 kHz")]
    [InlineData("44100,48000,96000", "44.1 · 48 · 96 kHz")]
    [InlineData("44100,22050,48000", "22.05 · 44.1 · 48 kHz")]
    [InlineData("2822400", "DSD64")]
    public void RateListsAreRangesOrLists(string rates, string expected)
    {
        List<uint> parsed = new List<uint>();
        foreach (string rate in rates.Split(',', StringSplitOptions.RemoveEmptyEntries))
            parsed.Add(uint.Parse(rate, CultureInfo.InvariantCulture));

        Assert.Equal(expected, this._formats.RateListLabel(parsed));
    }

    /// <summary>
    /// A count takes three significant digits and the largest unit it reaches
    /// </summary>
    /// <param name="value">The count</param>
    /// <param name="expected">The label</param>
    [Theory]
    [InlineData(0UL, "0")]
    [InlineData(999UL, "999")]
    [InlineData(1000UL, "1K")]
    [InlineData(1234UL, "1.23K")]
    [InlineData(999_500UL, "1M")]
    [InlineData(12_345_678UL, "12.3M")]
    [InlineData(4_560_000_000UL, "4.56B")]
    [InlineData(7_000_000_000_000UL, "7T")]
    [InlineData(123_456_789_012_345UL, "123T")]
    public void CountsAreCompact(ulong value, string expected)
    {
        Assert.Equal(expected, this._formats.CompactNumberLabel(value));
    }

    /// <summary>
    /// A stream is named in the short notation, with the channels only when they are not two
    /// </summary>
    [Fact]
    public void StreamsUseTheShortNotation()
    {
        Assert.Equal("PCM 96 kHz 24-bit", this._formats.StreamLabel(new StepFormat.Pcm(96_000, PcmSampleType.SignedInteger, 24, 2)));
        Assert.Equal("PCM 48 kHz 32-bit float 1 ch", this._formats.StreamLabel(new StepFormat.Pcm(48_000, PcmSampleType.Float, 32, 1)));
        Assert.Equal("PCM 44.1 kHz integer", this._formats.StreamLabel(new StepFormat.Pcm(44_100, PcmSampleType.SignedInteger, 0, 2)));
        Assert.Equal("DSD256 6 ch", this._formats.StreamLabel(new StepFormat.Dsd(11_289_600, 6)));
        Assert.Equal("Opus 48 kHz · 192 kbps", this._formats.StreamLabel(new StepFormat.Opus(48_000, 2, 192)));
    }

    /// <summary>
    /// A PCM sample names its type, and its slot when wider than the valid bits
    /// </summary>
    [Fact]
    public void SamplesNameTypeAndSlot()
    {
        Assert.Equal("32-bit float", this._formats.SampleLabel(new AudioFormat.Pcm(PcmSampleType.Float, 32, 32, Endianness.Little, 48_000, 2)));
        Assert.Equal("24-bit", this._formats.SampleLabel(new AudioFormat.Pcm(PcmSampleType.SignedInteger, 24, 24, Endianness.Little, 48_000, 2)));
        Assert.Equal("24-bit in 32", this._formats.SampleLabel(new AudioFormat.Pcm(PcmSampleType.SignedInteger, 24, 32, Endianness.Little, 48_000, 2)));
    }

    /// <summary>
    /// A running time shows its two largest units
    /// </summary>
    [Fact]
    public void UptimesShowTheTwoLargestUnits()
    {
        Assert.Equal("2 d 3 h", this._formats.UptimeLabel(new TimeSpan(2, 3, 4, 5)));
        Assert.Equal("2 h 05 min", this._formats.UptimeLabel(new TimeSpan(2, 5, 9)));
        Assert.Equal("11 min 07 s", this._formats.UptimeLabel(new TimeSpan(0, 11, 7)));
        Assert.Equal("42 s", this._formats.UptimeLabel(TimeSpan.FromSeconds(42)));
    }

    /// <summary>
    /// An error code takes the text of its reason, else its own, else the text of an unknown code, with its values
    /// </summary>
    [Fact]
    public void ErrorCodesTakeTheTextOfTheirReason()
    {
        Dictionary<string, string> range = new Dictionary<string, string> { ["reason"] = "out_of_range", ["field"] = "gain_db", ["min"] = "-1200.5", ["max"] = "24" };
        Assert.Equal("Gain (dB) must be between -1,200.5 and 24.", this._localizer.ErrorText("invalid_profile", range));

        Dictionary<string, string> unknownReason = new Dictionary<string, string> { ["reason"] = "no_such_reason" };
        Assert.Equal("The profile is not valid.", this._localizer.ErrorText("invalid_profile", unknownReason));

        Dictionary<string, string> impulse = new Dictionary<string, string> { ["impulse"] = "1234", ["rate"] = "96000" };
        Assert.Equal("The impulse “1234” has no variant at 96,000 Hz.", this._localizer.ErrorText("fir_variant_missing", impulse));

        Assert.Equal("The server reported an error (no_such_code).", this._localizer.ErrorText("no_such_code", null));

        Dictionary<string, string> channels = new Dictionary<string, string> { ["reason"] = "channel_count" };
        Assert.Equal("The file must have 1, 2 or 4 channels.", this._localizer.ErrorText("invalid_impulse", channels));
    }

    /// <summary>
    /// A noise shaping filter missing at the output rate names the rates where it is available
    /// </summary>
    [Fact]
    public void UnavailableNoiseShapingNamesItsRates()
    {
        string rates = this._formats.RateListLabel([44_100, 48_000, 88_200, 96_000, 192_000]);
        Assert.Equal(
            "PCM: the Shibata A0 noise shaping does not exist at 176.4 kHz: it is available at 44.1 · 48 · 88.2 · 96 · 192 kHz. Choose another dither or another rate.",
            this._localizer["issues.noiseShapingUnavailable", "PCM: ", "Shibata A0", this._formats.RateLabel(176_400), rates].Value);
    }

    /// <summary>
    /// A failed request reads as an expired session, as the text of its code, or as the fallback
    /// </summary>
    [Fact]
    public void FailedRequestsReadAsTheirCode()
    {
        Assert.Equal("The session has expired. Sign in again.", this._localizer.ApiErrorMessage(new ApiException(HttpStatusCode.Unauthorized, new ErrorBody("wrong_credentials", null, null))));
        Assert.Equal("The password or the code is not correct, or the code was already used.", this._localizer.ApiErrorMessage(new ApiException(HttpStatusCode.Forbidden, new ErrorBody("wrong_credentials", null, null)), "fallback"));
        Assert.Equal("fallback", this._localizer.ApiErrorMessage(new ApiException(HttpStatusCode.BadGateway, null), "fallback"));
        Assert.Equal("An error occurred.", this._localizer.ApiErrorMessage(new HttpRequestException("down")));
    }

    /// <summary>
    /// Only a transport failure or an error status of the server is worth a retry
    /// </summary>
    [Fact]
    public void OnlyFailuresOfTheServerAreRetryable()
    {
        Assert.True(new HttpRequestException("down").IsRetryable());
        Assert.True(new ApiException(HttpStatusCode.InternalServerError, null).IsRetryable());
        Assert.True(new ApiException(HttpStatusCode.ServiceUnavailable, null).IsRetryable());
        Assert.False(new ApiException(HttpStatusCode.NotFound, null).IsRetryable());
        Assert.False(new InvalidOperationException().IsRetryable());
    }

    #endregion
}
