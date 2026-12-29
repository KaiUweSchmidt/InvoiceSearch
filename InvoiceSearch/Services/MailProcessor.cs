using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using InvoiceSearch.Models;
using MimeKit;

namespace InvoiceSearch.Services;

/// <summary>
/// An email to process. The content of its attachments is loaded only when needed.
/// </summary>
public sealed record MailToProcess(
    uint Uid,
    string From,
    string Subject,
    DateTime ReceivedDate,
    IReadOnlyList<AttachmentSource> Attachments);

/// <summary>
/// A supported attachment. <see cref="LoadAsync"/> returns its MIME part, or <c>null</c> if it has no content.
/// </summary>
public sealed record AttachmentSource(string FileName, Func<CancellationToken, Task<MimePart?>> LoadAsync);

/// <summary>
/// Extracts and classifies the attachments of fetched emails, independent of IMAP.
/// Every supported attachment is returned for caching, invoice or not.
/// </summary>
public sealed class MailProcessor
{
    private readonly IInvoiceClassifier _classifier;
    private readonly IReadOnlyList<ClassificationRule>? _rules;
    private readonly int _maxAttachmentBytes;
    private readonly ManualDecisionIndex? _manualDecisions;

    public MailProcessor(
        IInvoiceClassifier classifier,
        IReadOnlyList<ClassificationRule>? rules,
        int maxAttachmentBytes = AttachmentTextExtractor.MaxAttachmentBytes,
        ManualDecisionIndex? manualDecisions = null)
    {
        ArgumentNullException.ThrowIfNull(classifier);
        _classifier = classifier;
        _rules = rules;
        _maxAttachmentBytes = maxAttachmentBytes;
        _manualDecisions = manualDecisions;
    }

    /// <summary>
    /// Highest UID whose attachments were all processed and returned. Emails are processed in UID order,
    /// so every email up to this UID is complete.
    /// </summary>
    public uint? LastCompletedUid { get; private set; }

    public int MailsWithAttachments { get; private set; }

    /// <summary>
    /// Attachments that could not be checked (broken or too large file, unusable classifier answer). They are cached
    /// as non-invoices so that a later reclassification can reach them.
    /// </summary>
    public int UncheckedAttachments { get; private set; }

    /// <summary>
    /// PDFs without a text layer (e.g. scans). They are cached as non-invoices without asking the classifier.
    /// </summary>
    public int PdfsWithoutText { get; private set; }

    /// <summary>
    /// Processes the emails in UID order and returns the documents of an email only after all of its
    /// attachments are done. Throws <see cref="ClassifierUnavailableException"/> if the classifier fails;
    /// <see cref="LastCompletedUid"/> then stays at the last complete email.
    /// </summary>
    public async IAsyncEnumerable<CachedDocument> ProcessAsync(
        int accountId,
        IEnumerable<MailToProcess> mails,
        IProgress<string>? progress = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mails);

        var processed = 0;
        foreach (var mail in mails.OrderBy(m => m.Uid))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (mail.Attachments.Count > 0)
            {
                MailsWithAttachments++;
                var documents = new List<CachedDocument>(mail.Attachments.Count);

                foreach (var attachment in WithUniqueNames(mail.Attachments))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    processed++;
                    progress?.Report($"Analysiere Anhang \"{attachment.FileName}\" ({processed})...");
                    documents.Add(await ProcessAttachmentAsync(accountId, mail, attachment, progress, cancellationToken));
                }

                foreach (var document in documents)
                    yield return document;
            }

            LastCompletedUid = mail.Uid;
        }
    }

    /// <summary>
    /// The attachment name is part of the cache key, so attachments of one email with the same name would
    /// overwrite each other. Later ones get a numbered name: "Rechnung.pdf", "Rechnung (2).pdf".
    /// </summary>
    public static IReadOnlyList<AttachmentSource> WithUniqueNames(IReadOnlyList<AttachmentSource> attachments)
    {
        ArgumentNullException.ThrowIfNull(attachments);

        var used = new HashSet<string>(attachments.Select(a => a.FileName), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<AttachmentSource>(attachments.Count);
        foreach (var attachment in attachments)
        {
            if (seen.Add(attachment.FileName))
            {
                result.Add(attachment);
                continue;
            }

            var extension = Path.GetExtension(attachment.FileName);
            var name = attachment.FileName[..^extension.Length];
            string unique;
            var number = 2;
            do
            {
                unique = $"{name} ({number++}){extension}";
            }
            while (!used.Add(unique));

            seen.Add(unique);
            result.Add(attachment with { FileName = unique });
        }

        return result;
    }

    /// <summary>
    /// Calls the classifier and turns its outage (HTTP error, timeout) into <see cref="ClassifierUnavailableException"/>.
    /// Cancellation by <paramref name="cancellationToken"/> stays an <see cref="OperationCanceledException"/>.
    /// </summary>
    public static async Task<InvoiceAnalysis?> ClassifyAsync(
        IInvoiceClassifier classifier,
        ClassificationInput input,
        IReadOnlyList<ClassificationRule>? rules,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(classifier);

        try
        {
            return await classifier.AnalyzeDocumentAsync(input, rules, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new ClassifierUnavailableException(ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ClassifierUnavailableException(ex);
        }
    }

    /// <summary>Why the classifier returned no analysis: the text is empty or the model's answer was unusable.</summary>
    public const string NoAnswerReason = "keine verwertbare Antwort der Klassifizierung";

    /// <summary>
    /// Log line naming why a document is no invoice, so that a missed invoice can be traced: an Exclude rule decided
    /// without asking the model, otherwise the model did, possibly with a hint (the matched rule's label).
    /// </summary>
    public static string RejectionMessage(string attachmentName, string? matchedRule, IReadOnlyList<ClassificationRule>? rules)
    {
        var isExcludeRule = matchedRule is not null && rules is not null && rules.Any(r =>
            r.Action == ClassificationRuleMatcher.ExcludeAction && r.Name == matchedRule);
        var reason = isExcludeRule ? $"Regel \"{matchedRule}\""
            : matchedRule is not null ? $"Modell ({matchedRule})"
            : "Modell";
        return $"Anhang \"{attachmentName}\" ist keine Rechnung laut {reason}.";
    }

    private async Task<CachedDocument> ProcessAttachmentAsync(
        int accountId, MailToProcess mail, AttachmentSource attachment, IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var document = new CachedDocument
        {
            AccountId = accountId,
            Uid = mail.Uid,
            AttachmentName = attachment.FileName,
            From = mail.From,
            ReceivedDate = mail.ReceivedDate,
            Subject = mail.Subject,
            IsInvoice = false
        };

        var part = await attachment.LoadAsync(cancellationToken);
        if (part?.Content is null)
        {
            UncheckedAttachments++;
            progress?.Report($"Anhang \"{attachment.FileName}\" hat keinen Inhalt und wird nicht geprüft.");
            return document;
        }

        byte[] data = [];
        string text;
        try
        {
            var decoded = await DecodeLimitedAsync(part.Content, cancellationToken);
            if (decoded is null)
            {
                // Not stored either: the bytes would bloat the cache, and nothing could ever check them.
                UncheckedAttachments++;
                progress?.Report($"Anhang \"{attachment.FileName}\" ist größer als {_maxAttachmentBytes / (1024 * 1024)} MB und wird nicht geprüft.");
                return document;
            }

            data = decoded;
            text = AttachmentTextExtractor.ExtractText(attachment.FileName, data, part.ContentType.Charset);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Broken attachments come from arbitrary senders; PdfPig throws various exception types.
            UncheckedAttachments++;
            progress?.Report($"Anhang \"{attachment.FileName}\" ist nicht lesbar und wird nicht geprüft.");
            return document with { AttachmentData = data };
        }

        document = document with { DocumentText = text, AttachmentData = data };

        var isPdf = AttachmentTextExtractor.IsPdf(attachment.FileName);
        var embeddedEInvoice = isPdf ? PdfTextExtractor.ExtractEmbeddedEInvoice(data) : null;
        if (string.IsNullOrWhiteSpace(text) && isPdf && embeddedEInvoice is null)
        {
            PdfsWithoutText++;
            progress?.Report($"Anhang \"{attachment.FileName}\" ist ein PDF ohne Text und wird übersprungen.");
            return document;
        }

        SimilarDecision? similar = null;
        if (_manualDecisions is not null && await _manualDecisions.EmbedAsync(text, cancellationToken) is { } embedding)
        {
            document = document with { Embedding = embedding, EmbeddingModel = _manualDecisions.Model };
            similar = _manualDecisions.FindSimilar(embedding, CachedDocument.ComputeContentHash(data));
        }

        var analysis = await ClassifyAsync(
            _classifier,
            new ClassificationInput(text, mail.From, mail.Subject, attachment.FileName, embeddedEInvoice, mail.ReceivedDate, similar),
            _rules, cancellationToken);

        if (analysis is null)
        {
            UncheckedAttachments++;
            progress?.Report($"Anhang \"{attachment.FileName}\" wird nicht geprüft: {NoAnswerReason}.");
            return document;
        }

        if (!analysis.IsInvoice)
            progress?.Report(RejectionMessage(attachment.FileName, analysis.MatchedRule, _rules));

        return document with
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
        };
    }

    /// <summary>
    /// Decodes the attachment (base64, quoted-printable) and returns <c>null</c> as soon as it exceeds
    /// the size limit, so an oversized attachment never sits in memory as a whole decoded copy.
    /// </summary>
    private async Task<byte[]?> DecodeLimitedAsync(IMimeContent content, CancellationToken cancellationToken)
    {
        await using var decoded = content.Open();
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await decoded.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (output.Length + read > _maxAttachmentBytes)
                return null;
            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }
}
