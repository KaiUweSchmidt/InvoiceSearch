using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InvoiceSearch.Models;

/// <summary>
/// Reads an invoice number the model returned as a string or as an integer, cleaned by <see cref="Normalize"/>;
/// anything unusable becomes <c>null</c> instead of failing the whole analysis.
/// </summary>
public sealed class LenientInvoiceNumberConverter : JsonConverter<string?>
{
    /// <summary>Longer values are no invoice number but model chatter or document text.</summary>
    public const int MaxLength = 64;

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return Normalize(reader.GetString());
            case JsonTokenType.Number:
                return reader.TryGetInt64(out var number) ? number.ToString(CultureInfo.InvariantCulture) : null;
            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
        => writer.WriteStringValue(value);

    /// <summary>Cleans an invoice number, see <see cref="ModelAnswerText.Clean"/>.</summary>
    public static string? Normalize(string? text) => ModelAnswerText.Clean(text, MaxLength);
}
