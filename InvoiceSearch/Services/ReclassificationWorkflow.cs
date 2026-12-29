using InvoiceSearch.Data;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// Classifies all cached documents again, except those classified by hand.
/// The counters stay readable after an aborted run.
/// </summary>
public sealed class ReclassificationWorkflow(
    DocumentCacheRepository cache, IInvoiceClassifier classifier, ITextEmbedder? embedder = null)
{
    private ManualDecisionIndex? _manualDecisions;

    /// <summary>The classification of a document was stored.</summary>
    public event Action<InvoiceSearchResult>? DocumentUpdated;

    public int Updated { get; private set; }

    public int UncheckedDocuments { get; private set; }

    public int WithoutText { get; private set; }

    /// <summary>The embedding model was unavailable; manual decisions were not compared with the documents.</summary>
    public bool SimilarityUnavailable => _manualDecisions?.IsUnavailable == true;

    public async Task RunAsync(
        IReadOnlyList<ClassificationRule> rules,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (embedder is not null)
            _manualDecisions = await ManualDecisionIndex.LoadAsync(cache, embedder, progress, cancellationToken);

        var reclassifier = new DocumentReclassifier(classifier, cache, _manualDecisions);
        var documents = cache.GetAllCachedResults().Where(r => !r.ClassifiedManually).ToList();

        for (var i = 0; i < documents.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report($"Klassifiziere \"{documents[i].AttachmentName}\" neu ({i + 1}/{documents.Count})...");

            var result = await reclassifier.ReclassifyAsync(documents[i], rules, cancellationToken);
            switch (result.Outcome)
            {
                case DocumentReclassifier.Outcome.NoText:
                    WithoutText++;
                    break;
                case DocumentReclassifier.Outcome.Unchecked:
                    UncheckedDocuments++;
                    progress?.Report($"\"{documents[i].AttachmentName}\" bleibt unverändert: {MailProcessor.NoAnswerReason}.");
                    break;
                case DocumentReclassifier.Outcome.Updated:
                    Updated++;
                    var updated = result.Updated!;
                    if (!updated.IsInvoice)
                        progress?.Report(MailProcessor.RejectionMessage(updated.AttachmentName, updated.MatchedRule, rules));
                    DocumentUpdated?.Invoke(updated);
                    break;
            }
        }
    }
}
