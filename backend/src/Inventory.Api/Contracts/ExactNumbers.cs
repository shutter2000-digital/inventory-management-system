using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Inventory.Api.Contracts;

[JsonConverter(typeof(DecimalStringConverter))]
public readonly partial record struct DecimalString
{
    public const string Pattern = "^-?(0|[1-9][0-9]{0,11})([.][0-9]{1,6})?$";
    public const decimal MaximumMagnitude = 999999999999.999999m;

    public DecimalString(decimal value)
    {
        var scale = (decimal.GetBits(value)[3] >> 16) & 255;
        if (value < -MaximumMagnitude || value > MaximumMagnitude || scale > 6)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "The quantity exceeds the exact transport range or scale.");
        }
        Value = value;
    }

    public decimal Value { get; }

    public static bool TryParse(string? input, out DecimalString result)
    {
        result = default;
        if (input is null || !Syntax().IsMatch(input) || !decimal.TryParse(input,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }
        result = new DecimalString(value);
        return true;
    }

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(Pattern, RegexOptions.CultureInvariant)]
    private static partial Regex Syntax();
}

[JsonConverter(typeof(RevisionStringConverter))]
public readonly partial record struct RevisionString
{
    public const string Pattern = "^(0|[1-9][0-9]{0,18})$";

    public RevisionString(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        Value = value;
    }

    public long Value { get; }

    public static bool TryParse(string? input, out RevisionString result)
    {
        result = default;
        if (input is null || !Syntax().IsMatch(input)
            || !long.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }
        result = new RevisionString(value);
        return true;
    }

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(Pattern, RegexOptions.CultureInvariant)]
    private static partial Regex Syntax();
}

internal sealed class DecimalStringConverter : JsonConverter<DecimalString>
{
    public override DecimalString Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && DecimalString.TryParse(reader.GetString(), out var quantity)
            ? quantity : throw new JsonException("Expected an exact quantity string.");

    public override void Write(Utf8JsonWriter writer, DecimalString value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

internal sealed class RevisionStringConverter : JsonConverter<RevisionString>
{
    public override RevisionString Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && RevisionString.TryParse(reader.GetString(), out var revision)
            ? revision : throw new JsonException("Expected a nonnegative 64-bit revision string.");

    public override void Write(Utf8JsonWriter writer, RevisionString value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
