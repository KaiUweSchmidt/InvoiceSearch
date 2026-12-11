using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InvoiceSearch.Models;

/// <summary>
/// Reads an amount the model returned as a number or as a string ("123.45", "123,45", "1.234,56 EUR").
/// Anything unusable becomes <c>null</c> instead of failing the whole analysis.
/// </summary>
public sealed class LenientAmountConverter : JsonConverter<decimal?>
{
    public override decimal? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number:
                return reader.TryGetDecimal(out var number) ? number : null;
            case JsonTokenType.String:
                return ParseAmount(reader.GetString());
            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, decimal? value, JsonSerializerOptions options)
    {
        if (value.HasValue)
            writer.WriteNumberValue(value.Value);
        else
            writer.WriteNullValue();
    }

    internal static decimal? ParseAmount(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var cleaned = new string([.. text.Where(c => char.IsAsciiDigit(c) || c is '.' or ',' or '-')]);
        var lastComma = cleaned.LastIndexOf(',');
        var lastDot = cleaned.LastIndexOf('.');

        // The separator that comes last is the decimal one; a single separator type counts as decimal
        // only if it occurs once.
        char? decimalSeparator = (lastComma, lastDot) switch
        {
            (>= 0, >= 0) => lastComma > lastDot ? ',' : '.',
            (>= 0, _) => cleaned.Count(c => c == ',') == 1 ? ',' : null,
            (_, >= 0) => cleaned.Count(c => c == '.') == 1 ? '.' : null,
            _ => null
        };

        var normalized = decimalSeparator is { } separator
            ? string.Concat(cleaned.Where(c => c is not ('.' or ',') || c == separator)).Replace(separator, '.')
            : cleaned.Replace(".", "").Replace(",", "");

        return decimal.TryParse(normalized, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var amount) ? amount : null;
    }
}