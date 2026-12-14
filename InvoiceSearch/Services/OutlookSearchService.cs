using System.IO;
using System.Runtime.CompilerServices;
using InvoiceSearch.Data;
using InvoiceSearch.Models;
using MimeKit;

namespace InvoiceSearch.Services;

/// <summary>
/// Reads new emails of an Outlook folder and hands them to <see cref="MailProcessor"/>.
/// </summary>
public sealed class OutlookSearchService(OutlookSession session, AccountRepository accounts) : IMailFolderSearch
{
    private MailProcessor? _processor;

    public uint? LastProcessedUid => _processor?.LastCompletedUid;

    public int UncheckedAttachments => _processor?.UncheckedAttachments ?? 0;

    public int PdfsWithoutText => _processor?.PdfsWithoutText ?? 0;

    public uint? UidValidity => null;

    public bool UidValidityChanged => false;

    public async IAsyncEnumerable<CachedDocument> SearchAccountAsync(
        EmailAccount account,
        string folderName,
        IInvoiceClassifier classifier,
        IReadOnlyList<ClassificationRule>? classificationRules = null,
        uint? startAfterUid = null,
        uint? expectedUidValidity = null,
        IProgress<string>? progress = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(classifier);
        ArgumentException.ThrowIfNullOrWhiteSpace(folderName);

        _processor = null;
        progress?.Report($"Prüfe Outlook-Ordner \"{folderName}\"...");

        var rows = session.GetItemsWithAttachments(folderName);
        var selection = OutlookItemSelector.Select(rows, accounts.GetOutlookItemUids(account.Id, folderName), startAfterUid);

        // Stored before processing, so that an aborted search gives the same items the same numbers next time.
        if (selection.NewAssignments.Count > 0)
            accounts.AddOutlookItemUids(account.Id, folderName, selection.NewAssignments);

        progress?.Report($"{selection.Items.Count} neue E-Mails mit Anhängen in \"{folderName}\"...");

        var mails = new List<MailToProcess>(selection.Items.Count);
        foreach (var item in selection.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mails.Count % 25 == 0)
                progress?.Report($"Lese Anhänge in \"{folderName}\" ({mails.Count}/{selection.Items.Count})...");

            mails.Add(ToMail(folderName, item));
        }

        var processor = new MailProcessor(classifier, classificationRules);
        _processor = processor;

        await foreach (var document in processor.ProcessAsync(account.Id, mails, progress, cancellationToken))
            yield return document with { Folder = folderName };

        progress?.Report($"Konto \"{account.DisplayName}\", Ordner \"{folderName}\" abgeschlossen – {processor.MailsWithAttachments} E-Mails mit Anhängen geprüft.");
    }

    private MailToProcess ToMail(string folderName, OutlookItemToProcess item)
    {
        var entryId = item.Row.EntryId;
        var attachments = session.GetAttachments(folderName, entryId)
            .Where(a => AttachmentTextExtractor.IsSupported(a.FileName))
            .Select(a => new AttachmentSource(
                a.FileName,
                _ => Task.FromResult(ToMimePart(session.ReadAttachment(folderName, entryId, a.Index)))))
            .ToList();

        return new MailToProcess(item.Uid, item.Row.Sender, item.Row.Subject, item.Row.ReceivedTime, attachments);
    }

    /// <summary>
    /// Wraps the raw bytes of an Outlook attachment so that IMAP and Outlook share the same processing.
    /// The charset of an Outlook attachment is unknown, so text is read as UTF-8.
    /// </summary>
    public static MimePart? ToMimePart(byte[]? data) =>
        data is null ? null : new MimePart { Content = new MimeContent(new MemoryStream(data)) };
}
