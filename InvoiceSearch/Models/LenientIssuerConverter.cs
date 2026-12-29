using System.Text.Json;
using System.Text.Json.Serialization;

namespace InvoiceSearch.Models;

/// <summary>
/// Reads the issuer name, cleaned by <see cref="ModelAnswerText.Clean"/>. A number, object or list is no name and
/// becomes <c>null</c> instead of failing the whole analysis.
/// </summary>
public sealed class LenientIssuerConverter : JsonConverter<string?>
{
    /// <summary>Longer values are no company or person name but model chatter or document text.</summary>
    public const int MaxLength = 200;

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return ModelAnswerText.Clean(reader.GetString(), MaxLength);

        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
        => writer.WriteStringValue(value);
}
