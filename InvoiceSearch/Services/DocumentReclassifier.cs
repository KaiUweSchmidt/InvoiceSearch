using InvoiceSearch.Data;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// Classifies an already cached document again from its stored text (and, for PDFs, the XML of a
/// ZUGFeRD/Factur-X invoice in the stored attachment), without contacting the mail server. With
/// <paramref name="manualDecisions"/> a missing or outdated embedding is computed and stored, and a similar
/// manual decision is passed to the classifier.
/// </summary>
public sealed class DocumentReclassifier(
    IInvoiceClassifier classifier, DocumentCacheRepository cache, ManualDecisionIndex? manualDecisions = null)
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

        var attachmentData = cache.GetAttachmentData(document.AccountId, document.Folder, document.Uid, document.AttachmentName);
        var pdfData = AttachmentTextExtractor.IsPdf(document.AttachmentName) ? attachmentData : null;
        var (documentText, textChanged) = ReadDocumentText(document, attachmentData);
        var embeddedEInvoice = pdfData is { Length: > 0 } ? PdfTextExtractor.ExtractEmbeddedEInvoice(pdfData) : null;
        if (string.IsNullOrWhiteSpace(documentText) && embeddedEInvoice is null)
            return new Result(Outcome.NoText);

        var similar = await FindSimilarDecisionAsync(document, documentText, textChanged, cancellationToken);
        var analysis = await MailProcessor.ClassifyAsync(
            classifier,
            new ClassificationInput(
                documentText ?? string.Empty, document.From, document.Subject, document.AttachmentName, embeddedEInvoice,
                document.ReceivedDate, similar),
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
    /// Returns the cached text; for a PDF the text is extracted again from the stored attachment and replaces the
    /// cached one if it differs. Older versions cut the cached text off at the first null character, and the
    /// cached text of a PDF is only its visible text, so the XML of a ZUGFeRD/Factur-X invoice is read from the
    /// attachment anyway (see <see cref="PdfTextExtractor.ExtractEmbeddedEInvoice"/>). A text attachment is only
    /// decoded again if it is UTF-16 without byte order mark, which older versions read as UTF-8; the charset of
    /// its MIME part is not stored, so every other cached text stays.
    /// </summary>
    private (string? Text, bool Changed) ReadDocumentText(InvoiceSearchResult document, byte[]? attachmentData)
    {
        var cached = cache.GetDocumentText(document.AccountId, document.Folder, document.Uid, document.AttachmentName);
        var extracted = TryExtractText(document.AttachmentName, attachmentData);
        if (extracted is null || extracted == cached)
            return (cached, false);

        cache.UpdateDocumentText(document.AccountId, document.Folder, document.Uid, document.AttachmentName, extracted);
        return (extracted, true);
    }

    /// <summary>
    /// Uses the stored embedding if it belongs to the current model and text; otherwise computes and stores it.
    /// </summary>
    private async Task<SimilarDecision?> FindSimilarDecisionAsync(
        InvoiceSearchResult document, string? documentText, bool textChanged, CancellationToken cancellationToken)
    {
        if (manualDecisions is null || string.IsNullOrWhiteSpace(documentText))
            return null;

        var stored = textChanged
            ? null
            : cache.GetEmbedding(document.AccountId, document.Folder, document.Uid, document.AttachmentName);
        var vector = stored?.Model == manualDecisions.Model ? stored.Vector : null;
        if (vector is null)
        {
            vector = await manualDecisions.EmbedAsync(documentText, cancellationToken);
            if (vector is null)
                return null;

            cache.UpdateEmbedding(document.AccountId, document.Folder, document.Uid, document.AttachmentName,
                new DocumentEmbedding(manualDecisions.Model, vector));
        }

        return manualDecisions.FindSimilar(vector, document.ContentHash);
    }

    private static string? TryExtractText(string attachmentName, byte[]? data)
    {
        // The cache may hold attachments stored before the size limit existed.
        if (data is not { Length: > 0 } || data.Length > AttachmentTextExtractor.MaxAttachmentBytes)
            return null;

        if (!AttachmentTextExtractor.IsPdf(attachmentName) && AttachmentTextExtractor.DetectUtf16WithoutBom(data) is null)
            return null;

        try
        {
            return AttachmentTextExtractor.ExtractText(attachmentName, data, charset: null);
        }
        catch (Exception)
        {
            // PdfPig throws various exception types for broken documents; the cached text stays.
            return null;
        }
    }
}