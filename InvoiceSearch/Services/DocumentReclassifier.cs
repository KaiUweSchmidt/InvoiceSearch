using InvoiceSearch.Data;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// Classifies an already cached document again from its stored text (and, for PDFs, the XML of a
/// ZUGFeRD/Factur-X invoice in the stored attachment), without contacting the mail server.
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
        var embeddedEInvoice = ReadEmbeddedEInvoice(document);
        if (string.IsNullOrWhiteSpace(documentText) && embeddedEInvoice is null)
            return new Result(Outcome.NoText);

        var analysis = await MailProcessor.ClassifyAsync(
            classifier,
            new ClassificationInput(
                documentText ?? string.Empty, document.From, document.Subject, document.AttachmentName, embeddedEInvoice,
                document.ReceivedDate),
            rules, cancellationToken);

        if (analysis is null)
            return new Result(Outcome.Unchecked);

        if (!cache.UpdateClassification(
            document.AccountId, document.Folder, document.Uid, document.AttachmentName,
            analysis.IsInvoice, analysis.Amount, analysis.InvoiceDate, analysis.Issuer, analysis.MatchedRule,
            analysis.InvoiceNumber, analysis.IsAmountUncertain, analysis.IsIssuerUncertain, analysis.IsInvoiceNumberUncertain))
        {
            return new Result(Outcome.SkippedManual);
        }

        return new Result(Outcome.Updated, document with
        {
            IsInvoice = analysis.IsInvoice,
            InvoiceAmount = analysis.Amount,
            IsAmountUncertain = analysis.IsAmountUncertain,
            InvoiceDate = analysis.InvoiceDate,
            InvoiceIssuer = analysis.Issuer,
            IsIssuerUncertain = analysis.IsIssuerUncertain,
            InvoiceNumber = analysis.InvoiceNumber,
            IsInvoiceNumberUncertain = analysis.IsInvoiceNumberUncertain,
            MatchedRule = analysis.MatchedRule
        });
    }

    /// <summary>
    /// The cached text of a PDF is only its visible text, so the XML of a ZUGFeRD/Factur-X invoice is read again
    /// from the stored attachment; no schema change is needed.
    /// </summary>
    private string? ReadEmbeddedEInvoice(InvoiceSearchResult document)
    {
        if (!AttachmentTextExtractor.IsPdf(document.AttachmentName))
            return null;

        var data = cache.GetAttachmentData(document.AccountId, document.Folder, document.Uid, document.AttachmentName);
        return data is { Length: > 0 } ? PdfTextExtractor.ExtractEmbeddedEInvoice(data) : null;
    }
}