using System.Globalization;
using System.Text;

namespace InvoiceSearch.Services;

/// <summary>
/// Checks whether the issuer and the invoice number the model returned occur in the document text, so an invented
/// value can be marked as uncertain. Both checks are lenient on purpose: a false alarm on a correct value costs the
/// user more than a missed invented one. Text extracted from PDFs often loses or adds spaces, so both sides are
/// compared as letters and digits only.
/// </summary>
public static class InvoiceFieldVerifier
{
    /// <summary>
    /// Legal forms and other words that do not identify a company and are often left out or written differently,
    /// e.g. "GmbH &amp; Co. KG", "Ltd.", "www.…de". Compared after <see cref="Fold"/>.
    /// </summary>
    private static readonly HashSet<string> s_ignoredIssuerWords =
    [
        "gmbh", "mbh", "ges", "ag", "kg", "kgaa", "ohg", "gbr", "ug", "haftungsbeschraenkt", "ev", "eg", "se", "co",
        "und", "partg", "partgmbb", "ltd", "limited", "inc", "incorporated", "llc", "llp", "corp", "corporation",
        "plc", "sa", "sarl", "sas", "bv", "nv", "srl", "spa", "ab", "as", "oy", "kft", "sro", "the",
        "www", "com", "de", "net", "org", "eu"
    ];

    /// <summary>
    /// Returns <c>true</c> if every word of <paramref name="issuer"/> that identifies it occurs in the text.
    /// Ignored are case, punctuation, spaces, diacritics (ä = ae, ß = ss), single letters and legal forms
    /// (<see cref="s_ignoredIssuerWords"/>); the order of the words does not matter. An issuer that consists only
    /// of ignored words is not found.
    /// </summary>
    public static bool IssuerOccursIn(string issuer, string documentText)
    {
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentNullException.ThrowIfNull(documentText);

        var words = Words(Fold(issuer)).Where(w => w.Length > 1 && !s_ignoredIssuerWords.Contains(w)).ToList();
        if (words.Count == 0)
            return false;

        var text = Compact(Fold(documentText));
        return words.TrueForAll(w => text.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>
    /// Returns <c>true</c> if <paramref name="invoiceNumber"/> occurs in the text, ignoring case, spaces and
    /// punctuation (<c>RE-2026/07</c> matches <c>re 2026 07</c>). A number without letters or digits is not found.
    /// </summary>
    public static bool InvoiceNumberOccursIn(string invoiceNumber, string documentText)
    {
        ArgumentNullException.ThrowIfNull(invoiceNumber);
        ArgumentNullException.ThrowIfNull(documentText);

        var number = Compact(Fold(invoiceNumber));
        return number.Length > 0 && Compact(Fold(documentText)).Contains(number, StringComparison.Ordinal);
    }

    /// <summary>
    /// Lower case, German umlauts and ß spelled out, other diacritics removed.
    /// </summary>
    private static string Fold(string value)
    {
        var lower = value.Normalize(NormalizationForm.FormC).ToLowerInvariant()
            .Replace("ä", "ae", StringComparison.Ordinal)
            .Replace("ö", "oe", StringComparison.Ordinal)
            .Replace("ü", "ue", StringComparison.Ordinal)
            .Replace("ß", "ss", StringComparison.Ordinal)
            .Normalize(NormalizationForm.FormD);

        var folded = new StringBuilder(lower.Length);
        foreach (var c in lower)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                folded.Append(c);
        }

        return folded.ToString();
    }

    private static string Compact(string value)
        => string.Concat(value.Where(char.IsLetterOrDigit));

    private static IEnumerable<string> Words(string value)
    {
        var word = new StringBuilder();
        foreach (var c in value)
        {
            if (char.IsLetterOrDigit(c))
            {
                word.Append(c);
            }
            else if (word.Length > 0)
            {
                yield return word.ToString();
                word.Clear();
            }
        }

        if (word.Length > 0)
            yield return word.ToString();
    }
}
