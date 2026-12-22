using System.Globalization;
using System.Text;

namespace InvoiceSearch.Models;

/// <summary>
/// Cleans text fields of an invoice analysis. The values come from untrusted documents, read by the model or from an
/// e-invoice, so they may contain line breaks, bidi overrides, model chatter or placeholders instead of a value.
/// </summary>
public static class ModelAnswerText
{
    private static readonly HashSet<string> s_placeholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "null", "none", "n/a", "na", "unknown", "not available", "keine", "unbekannt"
    };

    /// <summary>
    /// Replaces control and format characters (line breaks, bidi overrides) by spaces, collapses whitespace and
    /// returns <c>null</c> for empty, placeholder, over-long or values without any letter or digit.
    /// A value in angle brackets is a placeholder copied from the prompt (e.g. <c>&lt;issuer name&gt;</c>).
    /// </summary>
    public static string? Clean(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > maxLength * 4)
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
        if (value.Length == 0 || value.Length > maxLength || value is ['<', .., '>']
            || s_placeholders.Contains(value) || !value.Any(char.IsLetterOrDigit))
        {
            return null;
        }

        return value;
    }
}
