using System.Text.RegularExpressions;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// A proposed Exclude rule derived from documents the user manually classified as "not an invoice".
/// </summary>
/// <param name="Pattern">Substring pattern (sender address or domain), usable as a rule pattern as is.</param>
/// <param name="ManualCount">Manually excluded documents the pattern covers.</param>
/// <param name="CollateralCount">Documents currently classified as invoice (not by hand) the pattern would also hit.</param>
public sealed record RuleSuggestion(string Pattern, int ManualCount, int CollateralCount);

/// <summary>Outcome of <see cref="RuleSuggestionService.EvaluateLeaveOneOut"/>.</summary>
/// <param name="ManualDocuments">Manually excluded documents that were held out one by one.</param>
/// <param name="Covered">Held-out documents a suggestion built from the others would have matched.</param>
/// <param name="ConfirmedInvoiceHits">Confirmed invoices that such a suggestion would have matched (should be 0).</param>
public sealed record SuggestionEvaluation(int ManualDocuments, int Covered, int ConfirmedInvoiceHits);

/// <summary>
/// Derives rule suggestions from manual decisions. Works on cached results only (sender, subject, attachment
/// name), so it is UI-free and needs no database access of its own.
/// </summary>
public static partial class RuleSuggestionService
{
    /// <summary>A pattern must cover at least this many manually excluded documents to be suggested.</summary>
    public const int MinManualCount = 2;

    [GeneratedRegex(@"<([^<>]+)>")]
    private static partial Regex AngleAddress();

    /// <summary>
    /// Suggests sender-based Exclude rules. A confirmed invoice (classified manually as invoice, or exported)
    /// that a pattern would hit rules the pattern out; so does an existing Exclude rule that already covers it.
    /// </summary>
    public static List<RuleSuggestion> Suggest(
        IReadOnlyCollection<InvoiceSearchResult> documents,
        IEnumerable<ClassificationRule>? existingRules = null,
        IEnumerable<string>? rejectedPatterns = null)
    {
        ArgumentNullException.ThrowIfNull(documents);

        var manual = documents.Where(IsManuallyExcluded).ToList();
        var confirmed = documents.Where(IsConfirmedInvoice).ToList();
        var others = documents.Where(d => d.IsInvoice && !d.ClassifiedManually).ToList();
        var excludeRules = (existingRules ?? []).Where(r => r.Action == ClassificationRuleMatcher.ExcludeAction).ToList();
        var rejected = (rejectedPatterns ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var suggestions = new List<RuleSuggestion>();
        foreach (var pattern in CandidatePatterns(manual))
        {
            if (excludeRules.Any(r => string.Equals(r.Pattern, pattern, StringComparison.OrdinalIgnoreCase)))
                continue;

            var covered = manual.Where(d => Matches(pattern, d)).ToList();
            if (covered.Count < MinManualCount
                || confirmed.Any(d => Matches(pattern, d))
                || covered.All(d => excludeRules.Any(r => Matches(r.Pattern, d))))
                continue;

            suggestions.Add(new RuleSuggestion(pattern, covered.Count, others.Count(d => Matches(pattern, d))));
        }

        // A domain pattern that covers exactly what one address pattern covers adds nothing but reach.
        return [.. suggestions
            .Where(s => !(IsDomainPattern(s.Pattern) && suggestions.Any(o => !IsDomainPattern(o.Pattern)
                && o.ManualCount == s.ManualCount && o.CollateralCount == s.CollateralCount
                && o.Pattern.EndsWith(s.Pattern, StringComparison.OrdinalIgnoreCase))))
            .Where(s => !rejected.Contains(s.Pattern))
            .OrderByDescending(s => s.ManualCount)
            .ThenBy(s => s.CollateralCount)
            .ThenBy(s => s.Pattern, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Holds out each manually excluded document in turn and checks whether suggestions built from the remaining
    /// decisions would have matched it, and whether any such suggestion would have hit a confirmed invoice.
    /// </summary>
    public static SuggestionEvaluation EvaluateLeaveOneOut(IReadOnlyList<InvoiceSearchResult> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);

        var confirmed = documents.Where(IsConfirmedInvoice).ToList();
        int total = 0, covered = 0, hits = 0;
        for (var i = 0; i < documents.Count; i++)
        {
            if (!IsManuallyExcluded(documents[i]))
                continue;

            total++;
            var rest = documents.Where((_, j) => j != i).ToList();
            var suggestions = Suggest(rest);
            if (suggestions.Any(s => Matches(s.Pattern, documents[i])))
                covered++;
            hits += suggestions.Count(s => confirmed.Any(d => Matches(s.Pattern, d)));
        }

        return new SuggestionEvaluation(total, covered, hits);
    }

    /// <summary>The sender address of a "Name &lt;address&gt;" or plain address string; the trimmed text if it has none.</summary>
    public static string ExtractAddress(string from)
    {
        var text = from?.Trim() ?? string.Empty;
        var match = AngleAddress().Match(text);
        return (match.Success ? match.Groups[1].Value : text).Trim();
    }

    private static bool IsManuallyExcluded(InvoiceSearchResult d) => d.ClassifiedManually && !d.IsInvoice;

    private static bool IsConfirmedInvoice(InvoiceSearchResult d) => (d.ClassifiedManually && d.IsInvoice) || d.ExportedDate is not null;

    private static bool IsDomainPattern(string pattern) => pattern.StartsWith('@');

    private static bool Matches(string pattern, InvoiceSearchResult d)
        => ClassificationRuleMatcher.IsMatch(pattern, new ClassificationInput(string.Empty, d.From, d.Subject, d.AttachmentName));

    private static IEnumerable<string> CandidatePatterns(IEnumerable<InvoiceSearchResult> manual)
    {
        var patterns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in manual)
        {
            var address = ExtractAddress(d.From);
            if (address.Length == 0)
                continue;

            patterns.Add(address);
            var at = address.LastIndexOf('@');
            if (at >= 0 && at < address.Length - 1)
                patterns.Add(address[at..]);
        }

        return patterns;
    }
}
