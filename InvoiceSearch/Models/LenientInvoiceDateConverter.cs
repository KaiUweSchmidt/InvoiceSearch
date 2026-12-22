using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InvoiceSearch.Models;

/// <summary>
/// Reads the invoice date as an ISO date (<c>yyyy-MM-dd</c>). Any other format, a number, object or list becomes
/// <c>null</c> instead of failing the whole analysis.
/// </summary>
public sealed class LenientInvoiceDateConverter : JsonConverter<string?>
{
    public const string Format = "yyyy-MM-dd";

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return null;
        }

        var value = ModelAnswerText.Clean(reader.GetString(), Format.Length);
        return DateOnly.TryParseExact(value, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? value
            : null;
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
        => writer.WriteStringValue(value);
}
