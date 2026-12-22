using System.Text.Json;
using System.Text.Json.Serialization;

namespace InvoiceSearch.Models;

/// <summary>
/// Reads the invoice decision as a boolean or as the string <c>"true"</c>/<c>"false"</c>. Anything else is no
/// decision: it fails the analysis, so the document counts as not checked instead of as a non-invoice.
/// </summary>
public sealed class LenientBooleanConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType switch
        {
            JsonTokenType.True => true,
            JsonTokenType.False => false,
            JsonTokenType.String when bool.TryParse(reader.GetString()?.Trim(), out var value) => value,
            _ => throw new JsonException($"Expected a boolean, got {reader.TokenType}.")
        };

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options)
        => writer.WriteBooleanValue(value);
}
