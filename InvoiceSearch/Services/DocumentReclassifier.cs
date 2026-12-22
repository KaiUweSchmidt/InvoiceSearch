using InvoiceSearch.Data;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// Classifies an already cached document again from its stored text, without contacting the mail server.
/// </summary>
public sealed class DocumentReclassifier(IInvoiceClassifier classifier, DocumentCacheRepository cache)
{
    public enum Outcome
    {
        /// <summary>The classification was stored; see <see cref="Result.Updated"/>.</summary>
        Updated,

        /// <summary>The document was classified by hand and stays as it is.</summary>
        SkippedManual,

        /// <summary>No text is cached, so there is nothing to classify.</summary>
        NoText,

        /// <summary>The classifier gave no usable answer; the stored classification is kept.</summary>
        Unchecked
    }

    public sealed record Result(Outcome Outcome, InvoiceSearchResult? Updated = null);

    /// <summary>
    /// Reclassifies one document and stores the result. Throws <see cref="ClassifierUnavailableException"/>
    /// if the classifier cannot be reached.
    /// </summary>
    public async Task<Result> ReclassifyAsync(
        InvoiceSearchResult document,
        IReadOnlyList<ClassificationRule>? rules,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (document.ClassifiedManually)
            return new Result(Outcome.SkippedManual);

        var documentText = cache.GetDocumentText(document.AccountId, document.Folder, document.Uid, document.AttachmentName);
        if (string.IsNullOrWhiteSpace(documentText))
            return new Result(Outcome.NoText);

        var analysis = await MailProcessor.ClassifyAsync(
            classifier,
            new ClassificationInput(documentText, document.From, document.Subject, document.AttachmentName),
            rules, cancellationToken);

        if (analysis is null)
            return new Result(Outcome.Unchecked);

        if (!cache.UpdateClassification(
            document.AccountId, document.Folder, document.Uid, document.AttachmentName,
            analysis.IsInvoice, analysis.Amount, analysis.InvoiceDate, analysis.Issuer, analysis.MatchedRule,
            analysis.InvoiceNumber))
        {
            return new Result(Outcome.SkippedManual);
        }

        return new Result(Outcome.Updated, document with
        {
            IsInvoice = analysis.IsInvoice,
            InvoiceAmount = analysis.Amount,
            InvoiceDate = analysis.InvoiceDate,
            InvoiceIssuer = analysis.Issuer,
            InvoiceNumber = analysis.InvoiceNumber,
            MatchedRule = analysis.MatchedRule
        });
    }
}