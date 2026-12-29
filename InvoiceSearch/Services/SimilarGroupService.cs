using InvoiceSearch.Data;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>A document that resembles the example of its group but is classified differently.</summary>
public sealed record SimilarMember(InvoiceSearchResult Document, double Similarity)
{
    public int Percent => (int)Math.Round(Similarity * 100);

    public string SimilarityText => $"{Percent} %";

    public string DecisionText => SimilarGroup.DecisionTextFor(Document.IsInvoice);
}

/// <summary>
/// A document classified by hand (the example) and the documents that resemble it most among all manual decisions,
/// at or above <see cref="ManualDecisionIndex.HintThreshold"/>, but are classified differently.
/// </summary>
public sealed record SimilarGroup(InvoiceSearchResult Example, IReadOnlyList<SimilarMember> Members)
{
    public bool IsInvoice => Example.IsInvoice;

    public string DecisionText => DecisionTextFor(IsInvoice);

    public int MemberCount => Members.Count;

    public static string DecisionTextFor(bool isInvoice) => isInvoice ? "Rechnung" : "keine Rechnung";
}

/// <summary>A rule proposed for a group: classifies its documents like the example.</summary>
/// <param name="Pattern">Sender address or domain shared by the documents.</param>
/// <param name="Action"><see cref="ClassificationRuleMatcher.ExcludeAction"/> or <see cref="ClassificationRuleMatcher.IncludeAction"/>.</param>
/// <param name="Covered">Documents of the group the pattern matches (all of them).</param>
/// <param name="Collateral">Other documents, not classified by hand, whose classification the rule would change.</param>
public sealed record GroupRuleSuggestion(string Pattern, string Action, int Covered, int Collateral)
{
    public string RuleName => Action == ClassificationRuleMatcher.ExcludeAction ? $"Kein Beleg: {Pattern}" : $"Rechnung: {Pattern}";
}

/// <summary>
/// Forms groups of documents that resemble a manual decision but are classified differently, from the stored
/// embeddings only (no Ollama needed), and applies the user's decision for a group.
/// </summary>
public static class SimilarGroupService
{
    /// <summary>
    /// Builds the groups, largest first. Each document joins the group of the manual decision it resembles most,
    /// as the hint in the prompt does; if that decision agrees with it, it joins none. Of several copies of the
    /// same content only one is listed, since a manual decision covers all of them.
    /// </summary>
    public static List<SimilarGroup> Build(
        IReadOnlyCollection<InvoiceSearchResult> documents,
        IReadOnlyCollection<StoredEmbedding> embeddings,
        double threshold = ManualDecisionIndex.HintThreshold)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(embeddings);

        var vectors = new Dictionary<(int, string, uint, string), float[]>();
        foreach (var e in embeddings)
            vectors[(e.AccountId, e.Folder, e.Uid, e.AttachmentName)] = e.Vector;

        float[]? VectorOf(InvoiceSearchResult d)
            => vectors.GetValueOrDefault((d.AccountId, d.Folder, d.Uid, d.AttachmentName));

        var examples = OnePerContent(documents.Where(d => d.ClassifiedManually))
            .Select(d => (Document: d, Vector: VectorOf(d)))
            .Where(x => x.Vector is not null)
            .ToList();

        var members = new Dictionary<InvoiceSearchResult, List<SimilarMember>>();
        foreach (var candidate in OnePerContent(documents.Where(d => !d.ClassifiedManually)))
        {
            if (VectorOf(candidate) is not { } vector)
                continue;

            (InvoiceSearchResult Example, double Similarity)? best = null;
            foreach (var (example, exampleVector) in examples)
            {
                if (candidate.ContentHash is not null && candidate.ContentHash == example.ContentHash)
                    continue;

                var similarity = ManualDecisionIndex.CosineSimilarity(vector, exampleVector!);
                if (similarity >= threshold && (best is null || similarity > best.Value.Similarity))
                    best = (example, similarity);
            }

            if (best is not { } found || found.Example.IsInvoice == candidate.IsInvoice)
                continue;

            if (!members.TryGetValue(found.Example, out var list))
                members[found.Example] = list = [];
            list.Add(new SimilarMember(candidate, found.Similarity));
        }

        return [.. members
            .Select(m => new SimilarGroup(m.Key, [.. m.Value.OrderByDescending(x => x.Similarity)]))
            .OrderByDescending(g => g.Members.Count)
            .ThenByDescending(g => g.Members[0].Similarity)];
    }

    /// <summary>
    /// Classifies the given members by hand like the example of their group (copies of their content included)
    /// and returns them with the new classification, for updating the overview.
    /// </summary>
    public static List<InvoiceSearchResult> ClassifyLikeExample(
        DocumentCacheRepository cache, SimilarGroup group, IEnumerable<SimilarMember> members)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(members);

        var changed = new List<InvoiceSearchResult>();
        foreach (var member in members)
        {
            var d = member.Document;
            cache.SetClassifiedManually(d.AccountId, d.Folder, d.Uid, d.AttachmentName, group.IsInvoice);
            changed.Add(d with { IsInvoice = group.IsInvoice, ClassifiedManually = true });
        }

        return changed;
    }

    /// <summary>
    /// Proposes a sender rule if the members (at least <see cref="RuleSuggestionService.MinManualCount"/>) share an
    /// address, or a domain of a mail provider that is not public. Returns <c>null</c> if they share neither, if a rule
    /// with that pattern exists, or if the rule would contradict a decision the user confirmed: an Exclude rule must
    /// not hit a confirmed invoice (classified by hand or exported), an Include rule no document classified by hand
    /// as non-invoice. <paramref name="textOf"/> supplies document texts, which a rule matches as well.
    /// </summary>
    public static GroupRuleSuggestion? SuggestRule(
        SimilarGroup group,
        IReadOnlyCollection<SimilarMember> members,
        IReadOnlyCollection<InvoiceSearchResult> documents,
        IEnumerable<ClassificationRule>? existingRules = null,
        Func<InvoiceSearchResult, string?>? textOf = null)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(documents);

        if (members.Count < RuleSuggestionService.MinManualCount)
            return null;

        var addresses = members.Select(m => RuleSuggestionService.ExtractAddress(m.Document.From)).ToList();
        if (addresses.Any(a => a.Length == 0))
            return null;

        string? pattern = null;
        if (addresses.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
        {
            pattern = addresses[0];
        }
        else
        {
            var domains = addresses.Select(DomainOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (domains is [{ Length: > 1 } domain] && !RuleSuggestionService.IsFreeMailDomain(domain[1..]))
                pattern = domain;
        }

        if (pattern is null
            || (existingRules ?? []).Any(r => string.Equals(r.Pattern, pattern, StringComparison.OrdinalIgnoreCase)))
            return null;

        bool Hit(InvoiceSearchResult d) => ClassificationRuleMatcher.IsMatch(
            pattern, new ClassificationInput(textOf?.Invoke(d) ?? string.Empty, d.From, d.Subject, d.AttachmentName));

        var contradicted = group.IsInvoice
            ? documents.Where(d => d.ClassifiedManually && !d.IsInvoice)
            : documents.Where(d => (d.ClassifiedManually && d.IsInvoice) || d.ExportedDate is not null);
        if (contradicted.Any(Hit))
            return null;

        var memberDocuments = members.Select(m => m.Document).ToList();
        var collateral = documents.Count(d => !d.ClassifiedManually && d.IsInvoice != group.IsInvoice
            && !memberDocuments.Any(m => m.IsCopyOf(d)) && Hit(d));

        return new GroupRuleSuggestion(
            pattern,
            group.IsInvoice ? ClassificationRuleMatcher.IncludeAction : ClassificationRuleMatcher.ExcludeAction,
            members.Count,
            collateral);
    }

    private static string DomainOf(string address)
    {
        var at = address.LastIndexOf('@');
        return at >= 0 && at < address.Length - 1 ? address[at..] : string.Empty;
    }

    private static IEnumerable<InvoiceSearchResult> OnePerContent(IEnumerable<InvoiceSearchResult> documents)
        => documents
            .GroupBy(d => d.ContentHash ?? $"\0{d.AccountId}\0{d.Folder}\0{d.Uid}\0{d.AttachmentName}")
            .Select(g => g.OrderBy(d => d.IsDuplicate).First());
}
