using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InvoiceSearch.Models;

/// <summary>
/// Reads an invoice number the model returned as a string or as an integer. The value comes from an
/// untrusted document via the model, so it is cleaned by <see cref="Normalize"/>; anything unusable becomes
/// <c>null</c> instead of failing the whole analysis.
/// </summary>
public sealed class LenientInvoiceNumberConverter : JsonConverter<string?>
{
    /// <summary>Longer values are no invoice number but model chatter or document text.</summary>
    public const int MaxLength = 64;

    private static readonly HashSet<string> s_placeholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "null", "none", "n/a", "na", "unknown", "not available", "keine", "unbekannt"
    };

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

    /// <summary>
    /// Replaces control and format characters (line breaks, bidi overrides) by spaces, collapses whitespace and
    /// returns <c>null</c> for empty, placeholder, over-long or values without any letter or digit.
    /// </summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength * 4)
            return null;

        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format)
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
                builder.Append(' ');
            pendingSpace = false;
            builder.Append(c);
        }

        var value = builder.ToString();
        if (value.Length is 0 or > MaxLength || s_placeholders.Contains(value) || !value.Any(char.IsLetterOrDigit))
            return null;

        return value;
    }
}
