using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// Searches one folder of an account for attachments; implemented for IMAP and for Outlook profiles.
/// </summary>
public interface IMailFolderSearch
{
    /// <summary>
    /// Highest number (IMAP UID or Outlook item number) whose attachments were all processed.
    /// </summary>
    uint? LastProcessedUid { get; }

    int UncheckedAttachments { get; }

    int PdfsWithoutText { get; }

    /// <summary>
    /// UidValidity of the searched IMAP folder; <c>null</c> for Outlook.
    /// </summary>
    uint? UidValidity { get; }

    bool UidValidityChanged { get; }

    IAsyncEnumerable<CachedDocument> SearchAccountAsync(
        EmailAccount account,
        string folderName,
        IInvoiceClassifier classifier,
        IReadOnlyList<ClassificationRule>? classificationRules = null,
        uint? startAfterUid = null,
        uint? expectedUidValidity = null,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);
}
