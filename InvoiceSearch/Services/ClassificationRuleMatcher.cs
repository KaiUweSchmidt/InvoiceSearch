using System.Text.RegularExpressions;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// The texts of a document that classification rules are matched against. <see cref="EmbeddedEInvoice"/> is the
/// invoice XML embedded in a ZUGFeRD/Factur-X PDF; rules do not see it, only the e-invoice reader does.
/// <see cref="ReceivedDate"/> is the email's receipt; it helps to read an ambiguous invoice date.
/// <see cref="SimilarDecision"/> is a hand-classified document the text strongly resembles; it is a hint for the model.
/// </summary>
public sealed record ClassificationInput(
    string DocumentText,
    string? From = null,
    string? Subject = null,
    string? AttachmentName = null,
    string? EmbeddedEInvoice = null,
    DateTime? ReceivedDate = null,
    SimilarDecision? SimilarDecision = null);

/// <summary>
/// Applies user-defined classification rules deterministically.
/// A pattern is a case-insensitive substring, or a regular expression when written as <c>/…/</c>.
/// Exclude rules take precedence over Include rules.
/// </summary>
public static class ClassificationRuleMatcher
{
    public const string ExcludeAction = "Exclude";
    public const string IncludeAction = "Include";

    // Patterns come from the user, the matched text from arbitrary senders: bound the regex runtime.
    private static readonly TimeSpan s_regexTimeout = TimeSpan.FromSeconds(1);
    private const RegexOptions RegexMatchOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>
    /// Returns the first matching Exclude rule, otherwise the first matching Include rule,
    /// otherwise <c>null</c>.
    /// </summary>
    public static ClassificationRule? FindMatch(IEnumerable<ClassificationRule>? rules, ClassificationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (rules is null)
            return null;

        var ruleList = rules as IReadOnlyList<ClassificationRule> ?? [.. rules];

        return ruleList.FirstOrDefault(r => r.Action == ExcludeAction && IsMatch(r.Pattern, input))
            ?? ruleList.FirstOrDefault(r => r.Action == IncludeAction && IsMatch(r.Pattern, input));
    }

    /// <summary>
    /// Checks the pattern against document text, sender, subject and attachment name.
    /// An empty or invalid pattern never matches.
    /// </summary>
    public static bool IsMatch(string? pattern, ClassificationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(pattern))
            return false;

        string[] fields = [input.DocumentText, input.From ?? "", input.Subject ?? "", input.AttachmentName ?? ""];

        if (TryGetRegex(pattern, out var regex))
            return fields.Any(f => IsRegexMatch(f, regex));

        return fields.Any(f => f.Contains(pattern, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Validates a pattern before it is saved. Returns <c>false</c> with an error message
    /// if the pattern is a regular expression that cannot be parsed.
    /// </summary>
    public static bool TryValidatePattern(string pattern, out string? error)
    {
        error = null;
        if (!TryGetRegex(pattern, out var regex))
            return true;

        try
        {
            _ = new Regex(regex, RegexMatchOptions, s_regexTimeout);
            return true;
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryGetRegex(string pattern, out string regex)
    {
        if (pattern.Length > 2 && pattern[0] == '/' && pattern[^1] == '/')
        {
            regex = pattern[1..^1];
            return true;
        }

        regex = string.Empty;
        return false;
    }

    private static bool IsRegexMatch(string text, string regex)
    {
        try
        {
            return Regex.IsMatch(text, regex, RegexMatchOptions, s_regexTimeout);
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            // An invalid or runaway pattern must not abort the search: the rule simply does not apply.
            return false;
        }
    }
}
