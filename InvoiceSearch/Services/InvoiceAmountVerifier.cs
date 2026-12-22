using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace InvoiceSearch.Services;

/// <summary>
/// Checks whether an amount the model returned actually occurs in the document text, so an invented amount
/// can be marked as uncertain.
/// </summary>
public static class InvoiceAmountVerifier
{
    private static readonly TimeSpan s_regexTimeout = TimeSpan.FromSeconds(1);

    private const string GroupSeparator = @"[.,'’\u00A0\u202F ]?";

    /// <summary>
    /// Returns <c>true</c> if <paramref name="amount"/> is written in the text in German or English notation,
    /// with or without thousands separators (<c>1.234,56</c>, <c>1,234.56</c>, <c>1 234,56</c>, <c>1234,56</c>).
    /// A whole amount also matches without decimals or as <c>50,-</c>. The sign is ignored.
    /// </summary>
    public static bool OccursIn(decimal amount, string documentText)
    {
        ArgumentNullException.ThrowIfNull(documentText);

        var digits = Math.Abs(amount).ToString("0.############################", CultureInfo.InvariantCulture).Split('.');
        var pattern = new StringBuilder(@"(?<!\d)(?<!\d[.,'’])");
        pattern.Append(IntegerPattern(digits[0]));
        pattern.Append(digits.Length == 1
            ? @"(?:[.,](?:0{1,2}|-{1,2}|–))?"
            : $"[.,]{digits[1]}0*");
        pattern.Append(@"(?![.,'’]?\d)");

        return Regex.IsMatch(documentText, pattern.ToString(), RegexOptions.CultureInvariant, s_regexTimeout);
    }

    private static string IntegerPattern(string integerDigits)
    {
        var firstGroupLength = integerDigits.Length % 3 is 0 ? 3 : integerDigits.Length % 3;
        var pattern = new StringBuilder(integerDigits[..firstGroupLength]);
        for (var i = firstGroupLength; i < integerDigits.Length; i += 3)
            pattern.Append(GroupSeparator).Append(integerDigits, i, 3);
        return pattern.ToString();
    }
}
