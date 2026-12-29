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

    // A domain rule on a public mail provider would exclude every future mail of unrelated private senders.
    private static readonly HashSet<string> s_freeMailDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "gmail.com", "googlemail.com", "gmx.de", "gmx.net", "gmx.at", "web.de", "t-online.de", "outlook.com",
        "outlook.de", "hotmail.com", "hotmail.de", "live.com", "live.de", "yahoo.com", "yahoo.de", "icloud.com",
        "me.com", "aol.com", "freenet.de", "posteo.de", "mailbox.org", "protonmail.com", "proton.me"
    };

    [GeneratedRegex(@"<([^<>]+)>")]
    private static partial Regex AngleAddress();

    /// <summary>
    /// Suggests sender-based Exclude rules. A confirmed invoice (classified manually as invoice, or exported)
    /// that a pattern would hit rules the pattern out; so does an existing Exclude rule that already covers it.
    /// A rule also matches the document text, so <paramref name="textOf"/> supplies it to count hits as the real
    /// rule would; without it only sender, subject and attachment name are checked.
    /// A domain pattern needs at least two distinct sender addresses and is never offered for free mail providers.
    /// </summary>
    public static List<RuleSuggestion> Suggest(
        IReadOnlyCollection<InvoiceSearchResult> documents,
        IEnumerable<ClassificationRule>? existingRules = null,
        IEnumerable<string>? rejectedPatterns = null,
        Func<InvoiceSearchResult, string?>? textOf = null)
    {
        ArgumentNullException.ThrowIfNull(documents);

        var texts = new Dictionary<InvoiceSearchResult, string>();
        string TextFor(InvoiceSearchResult d)
        {
            if (textOf is null)
                return string.Empty;
            if (!texts.TryGetValue(d, out var text))
                texts[d] = text = textOf(d) ?? string.Empty;
            return text;
        }

        bool Hit(string pattern, InvoiceSearchResult d) => Matches(pattern, d, TextFor(d));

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

            var covered = manual.Where(d => Hit(pattern, d)).ToList();
            if (covered.Count < MinManualCount
                || (IsDomainPattern(pattern)
                    && (s_freeMailDomains.Contains(pattern[1..])
                        || covered.Select(d => ExtractAddress(d.From)).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2))
                || confirmed.Any(d => Hit(pattern, d))
                || covered.All(d => excludeRules.Any(r => Hit(r.Pattern, d))))
                continue;

            suggestions.Add(new RuleSuggestion(pattern, covered.Count, others.Count(d => Hit(pattern, d))));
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
    public static SuggestionEvaluation EvaluateLeaveOneOut(
        IReadOnlyList<InvoiceSearchResult> documents, Func<InvoiceSearchResult, string?>? textOf = null)
    {
        ArgumentNullException.ThrowIfNull(documents);

        var cache = new Dictionary<InvoiceSearchResult, string>();
        string? cachedText(InvoiceSearchResult d)
        {
            if (textOf is null)
                return null;
            if (!cache.TryGetValue(d, out var text))
                cache[d] = text = textOf(d) ?? string.Empty;
            return text;
        }

        var confirmed = documents.Where(IsConfirmedInvoice).ToList();
        int total = 0, covered = 0, hits = 0;
        for (var i = 0; i < documents.Count; i++)
        {
            if (!IsManuallyExcluded(documents[i]))
                continue;

            total++;
            var rest = documents.Where((_, j) => j != i).ToList();
            var suggestions = Suggest(rest, textOf: cachedText);
            if (suggestions.Any(s => Matches(s.Pattern, documents[i], cachedText(documents[i]) ?? string.Empty)))
                covered++;
            hits += suggestions.Count(s => confirmed.Any(d => Matches(s.Pattern, d, cachedText(d) ?? string.Empty)));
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

    /// <summary>Whether <paramref name="domain"/> (without "@") belongs to a public mail provider.</summary>
    public static bool IsFreeMailDomain(string domain) => s_freeMailDomains.Contains(domain);

    private static bool IsManuallyExcluded(InvoiceSearchResult d) => d.ClassifiedManually && !d.IsInvoice;

    private static bool IsConfirmedInvoice(InvoiceSearchResult d) => (d.ClassifiedManually && d.IsInvoice) || d.ExportedDate is not null;

    private static bool IsDomainPattern(string pattern) => pattern.StartsWith('@');

    private static bool Matches(string pattern, InvoiceSearchResult d, string text = "")
        => ClassificationRuleMatcher.IsMatch(pattern, new ClassificationInput(text, d.From, d.Subject, d.AttachmentName));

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
