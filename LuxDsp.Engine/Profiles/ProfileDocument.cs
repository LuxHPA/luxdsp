// SPDX-FileCopyrightText: 2026 Simone Filippini <info@simonefilippini.it>
// SPDX-License-Identifier: GPL-3.0-or-later

using LuxHPA.Common.BaseModels;
using LuxHPA.Common.Converters;
using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuxDsp.Engine.Profiles;

/// <summary>
/// The DSP profile document: a name, a headroom and an ordered chain of elements. It holds the correction chain
/// alone: the conversion and the player it is applied to are chosen elsewhere.
/// </summary>
/// <param name="Format">Always <see cref="FormatName"/></param>
/// <param name="Version">The schema version, <see cref="SchemaVersion"/></param>
/// <param name="Name">The name the user gave the profile</param>
/// <param name="AutoHeadroom">
/// The server computes the headroom of every compiled chain from its peak gain; <paramref name="HeadroomDb"/>
/// applies only when this is off
/// </param>
/// <param name="HeadroomDb">The gain at the start of the chain, in dB, when the headroom is set by hand</param>
/// <param name="Elements">The chain, in processing order</param>
public sealed record ProfileDocument(
    string Format,
    uint Version,
    string Name,
    bool AutoHeadroom,
    double HeadroomDb,
    IReadOnlyList<Element> Elements)
{
    #region Constants

    /// <summary>
    /// Value of the <c>format</c> field of every profile document
    /// </summary>
    public const string FormatName = "luxhpa-dsp-profile";

    /// <summary>
    /// Document schema version this server reads and writes
    /// </summary>
    public const uint SchemaVersion = 1;

    /// <summary>
    /// Most elements a chain may hold
    /// </summary>
    public const int MaxElements = 64;

    /// <summary>
    /// Longest profile or element name, in characters
    /// </summary>
    public const int MaxNameCharacters = 128;

    /// <summary>
    /// Longest element id, in bytes
    /// </summary>
    public const int MaxIdBytes = 128;

    /// <summary>
    /// Accepted profile headroom and gain element level, in dB
    /// </summary>
    public static readonly ValueBounds LevelDb = new ValueBounds(-60.0, 24.0);

    /// <summary>
    /// Accepted equalizer frequency, in Hz
    /// </summary>
    public static readonly ValueBounds EqFrequencyHz = new ValueBounds(10.0, 96_000.0);

    /// <summary>
    /// Accepted equalizer quality factor
    /// </summary>
    public static readonly ValueBounds EqQ = new ValueBounds(0.05, 100.0);

    /// <summary>
    /// Accepted equalizer gain, in dB
    /// </summary>
    public static readonly ValueBounds EqGainDb = new ValueBounds(-24.0, 24.0);

    /// <summary>
    /// Accepted taps of an equalizer curve: from the minimum of sox_ng2 to the most whose coefficients
    /// fit the export of the response analysis
    /// </summary>
    public static readonly ValueBounds FirfitTaps = new ValueBounds(11.0, 524_287.0);

    /// <summary>
    /// Accepted delay, in milliseconds
    /// </summary>
    public static readonly ValueBounds DelayMs = new ValueBounds(0.0, 5_000.0);

    /// <summary>
    /// Accepted crossfeed cutoff, in Hz
    /// </summary>
    public static readonly ValueBounds CrossfeedCutoffHz = new ValueBounds(300.0, 2_000.0);

    /// <summary>
    /// Accepted crossfeed feed, in dB
    /// </summary>
    public static readonly ValueBounds CrossfeedFeedDb = new ValueBounds(1.0, 15.0);

    /// <summary>
    /// Prefix of an impulse id written as a URN
    /// </summary>
    private const string UuidUrnPrefix = "urn:uuid:";

    #endregion

    #region Public methods

    /// <summary>
    /// Refuses a document of another format or version
    /// </summary>
    /// <exception cref="EngineError">The format or the version is not this one</exception>
    public void CheckFormat()
    {
        if (this.Format != FormatName)
            throw EngineError.Unprocessable("unsupported_profile_format", new ErrorParameter("format", FormatName));

        if (this.Version != SchemaVersion)
            throw EngineError.Unprocessable("unsupported_profile_version", new ErrorParameter("version", this.Version));
    }

    /// <summary>
    /// Structural checks of the document, independent of rate and impulses, for a stream of
    /// <paramref name="streamChannels"/> channels. Returns the document with its name trimmed.
    /// </summary>
    /// <param name="streamChannels">The channels of the stream</param>
    /// <returns>The document with its name trimmed</returns>
    /// <exception cref="EngineError">The document is invalid</exception>
    public ProfileDocument Validate(ushort streamChannels)
    {
        this.CheckFormat();
        string name = this.TrimmedName() ?? throw Invalid("name_length", new ErrorParameter("max", MaxNameCharacters));

        CheckRange(this.HeadroomDb, LevelDb, "headroom_db", null);
        if (this.Elements.Count > MaxElements)
            throw Invalid("too_many_elements", new ErrorParameter("max", MaxElements));

        HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (Element element in this.Elements)
        {
            if (element.Id.Length == 0 || Encoding.UTF8.GetByteCount(element.Id) > MaxIdBytes || !ids.Add(element.Id))
                throw Invalid("element_id", new ErrorParameter("element", element.Id), new ErrorParameter("max", MaxIdBytes));

            if (element.Name.EnumerateRunes().Count() > MaxNameCharacters)
                throw Invalid("element_name_length", new ErrorParameter("element", element.Id), new ErrorParameter("max", MaxNameCharacters));

            ValidateElement(element, streamChannels);
        }

        return this with { Name = name };
    }

    /// <summary>
    /// Whether <paramref name="rate"/> is a PCM sample rate a chain may be compiled for
    /// </summary>
    /// <param name="rate">The rate</param>
    /// <returns>Whether the rate is from 8 kHz to 768 kHz</returns>
    public static bool ValidPcmRate(uint rate) => rate >= 8_000 && rate <= 768_000;

    #endregion

    #region Internal methods

    /// <summary>
    /// The name without surrounding whitespace, <see langword="null"/> when it is empty or longer than
    /// <see cref="MaxNameCharacters"/> characters
    /// </summary>
    /// <returns>The trimmed name; <see langword="null"/> when it is empty or too long</returns>
    internal string? TrimmedName()
    {
        string name = this.Name.Trim();
        return name.Length == 0 || name.EnumerateRunes().Count() > MaxNameCharacters ? null : name;
    }

    /// <summary>
    /// A document that fails the profile checks
    /// </summary>
    /// <param name="reason">The reason of the failure</param>
    /// <param name="parameters">The parameters of the reason</param>
    /// <returns>The <c>invalid_profile</c> error</returns>
    internal static EngineError Invalid(string reason, params ErrorParameter[] parameters) =>
        EngineError.Unprocessable("invalid_profile", [new ErrorParameter("reason", reason), .. parameters]);

    /// <summary>
    /// Whether the profile changes the signal: a gain set by hand or an element not bypassed
    /// </summary>
    /// <returns>Whether the profile changes the signal</returns>
    internal bool HasEffects() => (!this.AutoHeadroom && this.HeadroomDb != 0.0) || this.Elements.Any(element => !element.Bypass);

    #endregion

    #region Private methods

    /// <summary>
    /// Checks the fields of <paramref name="element"/> that depend on its type
    /// </summary>
    /// <param name="element">The element</param>
    /// <param name="streamChannels">The channels of the stream</param>
    /// <exception cref="EngineError">The element is invalid</exception>
    private static void ValidateElement(Element element, ushort streamChannels)
    {
        switch (element)
        {
            case EqElement eq:
                eq.Channels.Validate(streamChannels, eq.Id);
                CheckRange(eq.FrequencyHz, EqFrequencyHz, "frequency_hz", eq.Id);
                CheckRange(eq.Q, EqQ, "q", eq.Id);
                if (!eq.Shape.HasGain())
                {
                    if (eq.GainDb is not null)
                        throw Invalid("gain_not_accepted", new ErrorParameter("element", eq.Id));
                }
                else if (eq.GainDb is double eqGain)
                {
                    CheckRange(eqGain, EqGainDb, "gain_db", eq.Id);
                }
                else
                {
                    throw Invalid("gain_required", new ErrorParameter("element", eq.Id));
                }

                break;
            case FirElement fir:
                // The forms of an id the library accepts: hyphenated, simple, braced or as a URN
                string impulse = fir.ImpulseId.StartsWith(UuidUrnPrefix, StringComparison.Ordinal)
                    ? fir.ImpulseId.Substring(UuidUrnPrefix.Length)
                    : fir.ImpulseId;
                if (!Guid.TryParseExact(impulse, "D", out _) && !Guid.TryParseExact(impulse, "N", out _) && !Guid.TryParseExact(impulse, "B", out _))
                    throw Invalid("fir_impulse_required", new ErrorParameter("element", fir.Id));

                break;
            case GainElement gain:
                gain.Channels.Validate(streamChannels, gain.Id);
                CheckRange(gain.GainDb, LevelDb, "gain_db", gain.Id);
                break;
            case DelayElement delay:
                delay.Channels.Validate(streamChannels, delay.Id);
                CheckRange(delay.DelayMs, DelayMs, "delay_ms", delay.Id);
                break;
            case FirfitElement firfit:
                if (firfit.Knots.Count == 0)
                    throw Invalid("curve_without_knots", new ErrorParameter("element", firfit.Id));

                for (int index = 0; index < firfit.Knots.Count; index++)
                {
                    CheckRange(firfit.Knots[index].FrequencyHz, EqFrequencyHz, "frequency_hz", firfit.Id);
                    CheckRange(firfit.Knots[index].GainDb, EqGainDb, "gain_db", firfit.Id);
                    if (index > 0 && firfit.Knots[index].FrequencyHz <= firfit.Knots[index - 1].FrequencyHz)
                        throw Invalid("knots_not_increasing", new ErrorParameter("element", firfit.Id));
                }

                CheckRange(firfit.Taps, FirfitTaps, "taps", firfit.Id);
                break;
            case BiquadElement biquad:
                biquad.Channels.Validate(streamChannels, biquad.Id);
                double[] coefficients = [biquad.B0, biquad.B1, biquad.B2, biquad.A0, biquad.A1, biquad.A2];
                if (!coefficients.All(double.IsFinite) || biquad.A0 == 0.0)
                    throw Invalid("biquad_coefficients", new ErrorParameter("element", biquad.Id));

                // The poles lie inside the unit circle: |a2| < 1 and |a1| < 1 + a2, normalized by a0
                double a1 = biquad.A1 / biquad.A0;
                double a2 = biquad.A2 / biquad.A0;
                if (!(Math.Abs(a2) < 1.0 && Math.Abs(a1) < 1.0 + a2))
                    throw Invalid("biquad_unstable", new ErrorParameter("element", biquad.Id));

                break;
            case CrossfeedElement crossfeed:
                CheckRange(crossfeed.CutoffHz, CrossfeedCutoffHz, "cutoff_hz", crossfeed.Id);
                CheckRange(crossfeed.FeedDb, CrossfeedFeedDb, "feed_db", crossfeed.Id);
                CrossfeedPresetLevels? levels = crossfeed.Preset.Levels();
                if (levels is not null && (levels.CutoffHz != crossfeed.CutoffHz || levels.FeedDb != crossfeed.FeedDb))
                    throw Invalid("crossfeed_preset_fixed", new ErrorParameter("element", crossfeed.Id));

                break;
        }
    }

    /// <summary>
    /// Refuses a <paramref name="value"/> outside <paramref name="bounds"/>, a NaN included
    /// </summary>
    /// <param name="value">The value</param>
    /// <param name="bounds">The allowed range</param>
    /// <param name="field">The field the value is in</param>
    /// <param name="element">The id of the element the field belongs to; <see langword="null"/> for a field of the document</param>
    private static void CheckRange(double value, ValueBounds bounds, string field, string? element)
    {
        // Negated so that a NaN fails the check
        if (!(value >= bounds.Minimum && value <= bounds.Maximum))
        {
            throw element is null
                ? Invalid("out_of_range", new ErrorParameter("field", field), new ErrorParameter("min", bounds.Minimum), new ErrorParameter("max", bounds.Maximum))
                : Invalid("out_of_range", new ErrorParameter("element", element), new ErrorParameter("field", field), new ErrorParameter("min", bounds.Minimum), new ErrorParameter("max", bounds.Maximum));
        }
    }

    #endregion
}

/// <summary>
/// The accepted values of a field, both ends included
/// </summary>
/// <param name="Minimum">The lowest accepted value</param>
/// <param name="Maximum">The highest accepted value</param>
public sealed record ValueBounds(double Minimum, double Maximum);

/// <summary>
/// One element of the chain
/// </summary>
/// <param name="Id">Unique in the document</param>
/// <param name="Name">The name the user gave the element</param>
/// <param name="Bypass">Keeps the element in the document without compiling it</param>
[JsonConverter(typeof(ElementConverter))]
public abstract record Element(string Id, string Name, bool Bypass)
{
    /// <summary>
    /// Reads and writes an element as one object: <c>id</c>, <c>name</c> and <c>bypass</c>, then <c>type</c> and
    /// the fields of that type, whose unknown fields are refused. Of a field given twice the last one counts.
    /// </summary>
    public sealed class ElementConverter : JsonConverter<Element>
    {
        #region Static fields

        /// <summary>
        /// The fields every element has, whatever its type
        /// </summary>
        private static readonly string[] s_commonFields = ["id", "name", "bypass"];

        #endregion

        #region Public methods

        /// <inheritdoc/>
        public override Element Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using JsonDocument document = JsonDocument.ParseValue(ref reader);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException($"invalid type: {document.RootElement.ValueKind.ToString().ToLowerInvariant()}, expected an element object");

            Dictionary<string, JsonElement> fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                fields[property.Name] = property.Value;
            }

            foreach (string common in s_commonFields)
            {
                if (!fields.ContainsKey(common))
                    throw new JsonException($"missing field `{common}`");
            }

            if (!fields.Remove("type", out JsonElement tag))
                throw new JsonException("missing field `type`");

            string? name = tag.ValueKind == JsonValueKind.String ? tag.GetString() : tag.GetRawText();
            Type type = name switch
            {
                "eq" => typeof(EqElement),
                "fir" => typeof(FirElement),
                "gain" => typeof(GainElement),
                "delay" => typeof(DelayElement),
                "crossfeed" => typeof(CrossfeedElement),
                "firfit" => typeof(FirfitElement),
                "biquad" => typeof(BiquadElement),
                _ => throw new JsonException($"unknown variant `{name}`, expected one of `eq`, `fir`, `gain`, `delay`, `crossfeed`, `firfit`, `biquad`"),
            };

            ArrayBufferWriter<byte> buffer = new ArrayBufferWriter<byte>();
            using (Utf8JsonWriter writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartObject();
                foreach (KeyValuePair<string, JsonElement> field in fields)
                {
                    writer.WritePropertyName(field.Key);
                    field.Value.WriteTo(writer);
                }

                writer.WriteEndObject();
            }

            return (Element)JsonSerializer.Deserialize(buffer.WrittenSpan, options.GetTypeInfo(type))!;
        }

        /// <inheritdoc/>
        public override void Write(Utf8JsonWriter writer, Element value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("id", value.Id);
            writer.WriteString("name", value.Name);
            writer.WriteBoolean("bypass", value.Bypass);
            writer.WriteString("type", value switch
            {
                EqElement => "eq",
                FirElement => "fir",
                GainElement => "gain",
                DelayElement => "delay",
                CrossfeedElement => "crossfeed",
                FirfitElement => "firfit",
                BiquadElement => "biquad",
                _ => throw new JsonException("unknown element type"),
            });
            using JsonDocument kind = JsonSerializer.SerializeToDocument(value, options.GetTypeInfo(value.GetType()));
            foreach (JsonProperty property in kind.RootElement.EnumerateObject())
            {
                if (!s_commonFields.Contains(property.Name))
                    property.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        #endregion

        #region Properties

        /// <summary>
        /// A <c>null</c> element is refused like any other value that is not an element
        /// </summary>
        public override bool HandleNull => true;

        #endregion
    }
}

/// <summary>
/// A biquad equalizer band
/// </summary>
/// <param name="Id">Unique in the document</param>
/// <param name="Name">The name the user gave the element</param>
/// <param name="Bypass">Keeps the element in the document without compiling it</param>
/// <param name="Channels">The channels the band applies to</param>
/// <param name="Shape">The filter shape</param>
/// <param name="FrequencyHz">The centre or corner frequency</param>
/// <param name="Q">The quality factor</param>
/// <param name="GainDb">The gain of the shapes that take one</param>
public sealed record EqElement(
    string Id,
    string Name,
    bool Bypass,
    Channels Channels,
    EqShape Shape,
    double FrequencyHz,
    double Q,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? GainDb = null)
    : Element(Id, Name, Bypass);

/// <summary>
/// A FIR filter; routing and variants come from the impulse
/// </summary>
/// <param name="Id">Unique in the document</param>
/// <param name="Name">The name the user gave the element</param>
/// <param name="Bypass">Keeps the element in the document without compiling it</param>
/// <param name="ImpulseId">The impulse of the library</param>
public sealed record FirElement(string Id, string Name, bool Bypass, string ImpulseId) : Element(Id, Name, Bypass);

/// <summary>
/// A gain
/// </summary>
/// <param name="Id">Unique in the document</param>
/// <param name="Name">The name the user gave the element</param>
/// <param name="Bypass">Keeps the element in the document without compiling it</param>
/// <param name="Channels">The channels the gain applies to</param>
/// <param name="GainDb">The gain</param>
public sealed record GainElement(string Id, string Name, bool Bypass, Channels Channels, double GainDb) : Element(Id, Name, Bypass);

/// <summary>
/// A delay
/// </summary>
/// <param name="Id">Unique in the document</param>
/// <param name="Name">The name the user gave the element</param>
/// <param name="Bypass">Keeps the element in the document without compiling it</param>
/// <param name="Channels">The channels the delay applies to</param>
/// <param name="DelayMs">The delay, in milliseconds</param>
public sealed record DelayElement(string Id, string Name, bool Bypass, Channels Channels, double DelayMs) : Element(Id, Name, Bypass);

/// <summary>
/// The Bauer stereophonic-to-binaural filter for headphones: each channel receives the low frequencies of the
/// other
/// </summary>
/// <param name="Id">Unique in the document</param>
/// <param name="Name">The name the user gave the element</param>
/// <param name="Bypass">Keeps the element in the document without compiling it</param>
/// <param name="Preset">A named preset, or custom levels</param>
/// <param name="CutoffHz">Cutoff of the crossfed lows</param>
/// <param name="FeedDb">Level of the crossfed lows below the direct signal: a higher value is a weaker crossfeed</param>
public sealed record CrossfeedElement(string Id, string Name, bool Bypass, CrossfeedPreset Preset, double CutoffHz, double FeedDb)
    : Element(Id, Name, Bypass);

/// <summary>
/// An equalizer curve: a linear-phase FIR whose response follows a spline through the knots, flat beyond the first
/// and the last. It filters every channel.
/// </summary>
/// <param name="Id">Unique in the document</param>
/// <param name="Name">The name the user gave the element</param>
/// <param name="Bypass">Keeps the element in the document without compiling it</param>
/// <param name="Knots">The knots, by strictly increasing frequency</param>
/// <param name="Taps">The length of the FIR at every working rate; sox_ng2 makes an even one odd</param>
public sealed record FirfitElement(string Id, string Name, bool Bypass, IReadOnlyList<FirfitKnot> Knots, uint Taps) : Element(Id, Name, Bypass);

/// <summary>
/// A knot of an equalizer curve
/// </summary>
/// <param name="FrequencyHz">The frequency</param>
/// <param name="GainDb">The gain there</param>
public sealed record FirfitKnot(double FrequencyHz, double GainDb);

/// <summary>
/// A biquad given by its coefficients, <c>H(z) = (b0 + b1·z⁻¹ + b2·z⁻²) / (a0 + a1·z⁻¹ + a2·z⁻²)</c>, the same at
/// every working rate
/// </summary>
/// <param name="Id">Unique in the document</param>
/// <param name="Name">The name the user gave the element</param>
/// <param name="Bypass">Keeps the element in the document without compiling it</param>
/// <param name="Channels">The channels the biquad applies to</param>
/// <param name="B0">The coefficient of the input</param>
/// <param name="B1">The coefficient of the input one sample before</param>
/// <param name="B2">The coefficient of the input two samples before</param>
/// <param name="A0">The coefficient of the output, which the others are divided by</param>
/// <param name="A1">The coefficient of the output one sample before</param>
/// <param name="A2">The coefficient of the output two samples before</param>
public sealed record BiquadElement(
    string Id,
    string Name,
    bool Bypass,
    Channels Channels,
    double B0,
    double B1,
    double B2,
    double A0,
    double A1,
    double A2)
    : Element(Id, Name, Bypass);

/// <summary>
/// The levels of a crossfeed
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<CrossfeedPreset>))]
public enum CrossfeedPreset
{
    /// <summary>
    /// The bs2b default, 700 Hz and 4.5 dB
    /// </summary>
    Bauer,

    /// <summary>
    /// The Chu Moy levels, 700 Hz and 6 dB
    /// </summary>
    ChuMoy,

    /// <summary>
    /// The Jan Meier levels, 650 Hz and 9.5 dB
    /// </summary>
    Meier,

    /// <summary>
    /// The levels of the element
    /// </summary>
    Custom,
}

/// <summary>
/// The shape of an equalizer band
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<EqShape>))]
public enum EqShape
{
    /// <summary>
    /// A peaking band
    /// </summary>
    Peak,

    /// <summary>
    /// A low shelf
    /// </summary>
    LowShelf,

    /// <summary>
    /// A high shelf
    /// </summary>
    HighShelf,

    /// <summary>
    /// A second-order high pass
    /// </summary>
    HighPass,

    /// <summary>
    /// A second-order low pass
    /// </summary>
    LowPass,

    /// <summary>
    /// A band reject
    /// </summary>
    Notch,

    /// <summary>
    /// An all pass
    /// </summary>
    AllPass,
}

/// <summary>
/// The fixed values of a crossfeed preset
/// </summary>
/// <param name="CutoffHz">The cutoff, in Hz</param>
/// <param name="FeedDb">The feed, in dB</param>
public sealed record CrossfeedPresetLevels(double CutoffHz, double FeedDb);

/// <summary>
/// The fixed values of the crossfeed presets and the equalizer shapes
/// </summary>
public static class ProfileEnumExtensions
{
    #region Static fields

    /// <summary>
    /// Cutoff in Hz and feed in dB of the Bauer preset
    /// </summary>
    public static readonly CrossfeedPresetLevels BauerLevels = new CrossfeedPresetLevels(700.0, 4.5);

    /// <summary>
    /// Cutoff in Hz and feed in dB of the Chu Moy preset
    /// </summary>
    public static readonly CrossfeedPresetLevels ChuMoyLevels = new CrossfeedPresetLevels(700.0, 6.0);

    /// <summary>
    /// Cutoff in Hz and feed in dB of the Meier preset
    /// </summary>
    public static readonly CrossfeedPresetLevels MeierLevels = new CrossfeedPresetLevels(650.0, 9.5);

    #endregion

    #region Public methods

    /// <summary>
    /// Cutoff in Hz and feed in dB of a named preset; <see langword="null"/> for custom
    /// </summary>
    /// <param name="preset">The preset</param>
    /// <returns>The levels; <see langword="null"/> for custom</returns>
    public static CrossfeedPresetLevels? Levels(this CrossfeedPreset preset) => preset switch
    {
        CrossfeedPreset.Bauer => BauerLevels,
        CrossfeedPreset.ChuMoy => ChuMoyLevels,
        CrossfeedPreset.Meier => MeierLevels,
        _ => null,
    };

    /// <summary>
    /// Whether the shape takes a gain
    /// </summary>
    /// <param name="shape">The shape</param>
    /// <returns>Whether the shape takes a gain</returns>
    public static bool HasGain(this EqShape shape) => shape == EqShape.Peak || shape == EqShape.LowShelf || shape == EqShape.HighShelf;

    #endregion
}

/// <summary>
/// The channels an element applies to: every channel of the stream, or the listed ones by index from 1.
/// In JSON, <c>"all"</c> or the list.
/// </summary>
/// <param name="List">The listed channels; <see langword="null"/> for all</param>
[JsonConverter(typeof(ChannelsConverter))]
public sealed record Channels(IReadOnlyList<ushort>? List)
{
    #region Static fields

    /// <summary>
    /// Every channel of the stream
    /// </summary>
    public static readonly Channels All = new Channels((IReadOnlyList<ushort>?)null);

    #endregion

    #region Public methods

    /// <summary>
    /// The selected indices for a stream of <paramref name="count"/> channels, ascending
    /// </summary>
    /// <param name="count">The channels of the stream</param>
    /// <returns>The channel indices, from 1</returns>
    /// <exception cref="EngineError">A listed channel is beyond the stream</exception>
    public IReadOnlyList<ushort> Resolve(ushort count)
    {
        if (this.List is null)
            return Enumerable.Range(1, count).Select(channel => (ushort)channel).ToList();

        foreach (ushort channel in this.List)
        {
            if (channel > count)
                throw ProfileDocument.Invalid("channel_beyond_stream", new ErrorParameter("channel", channel), new ErrorParameter("count", count));
        }

        return this.List.Order().ToList();
    }

    /// <summary>
    /// A list is nonempty, with distinct indices from 1 that the stream has
    /// </summary>
    /// <param name="streamChannels">The channels of the stream</param>
    /// <param name="element">The id of the element the list belongs to</param>
    /// <exception cref="EngineError">The list is invalid</exception>
    public void Validate(ushort streamChannels, string element)
    {
        if (this.List is null)
            return;

        if (this.List.Count == 0 || this.List.Contains((ushort)0) || this.List.Distinct().Count() != this.List.Count)
            throw ProfileDocument.Invalid("channel_list", new ErrorParameter("element", element));

        ushort beyond = this.List.FirstOrDefault(channel => channel > streamChannels);
        if (beyond > 0)
            throw ProfileDocument.Invalid("channel_beyond_stream", new ErrorParameter("element", element), new ErrorParameter("channel", beyond), new ErrorParameter("count", streamChannels));
    }

    #endregion

    #region Nested classes

    /// <summary>
    /// Reads and writes <see cref="Channels"/> as <c>"all"</c> or the list of indices
    /// </summary>
    public sealed class ChannelsConverter : JsonConverter<Channels>
    {
        #region Public methods

        /// <inheritdoc/>
        public override Channels Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && reader.ValueTextEquals("all"u8))
                return All;

            if (reader.TokenType != JsonTokenType.StartArray)
                throw new JsonException("channels must be \"all\" or a list of channel indices");

            List<ushort> list = new List<ushort>();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (reader.TokenType != JsonTokenType.Number || !reader.TryGetUInt16(out ushort channel))
                    throw new JsonException("a channel index is an integer from 0 to 65535");

                list.Add(channel);
            }

            return new Channels(list);
        }

        /// <inheritdoc/>
        public override void Write(Utf8JsonWriter writer, Channels value, JsonSerializerOptions options)
        {
            if (value.List is null)
            {
                writer.WriteStringValue("all");
                return;
            }

            writer.WriteStartArray();
            foreach (ushort channel in value.List)
            {
                writer.WriteNumberValue(channel);
            }

            writer.WriteEndArray();
        }

        #endregion
    }

    #endregion
}
