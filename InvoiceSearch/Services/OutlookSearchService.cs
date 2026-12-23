using System.IO;
using System.Runtime.CompilerServices;
using InvoiceSearch.Data;
using InvoiceSearch.Models;
using MimeKit;

namespace InvoiceSearch.Services;

/// <summary>
/// The cached documents of an email moved from one folder and number to another.
/// </summary>
public sealed record OutlookRelocation(string FromFolder, uint FromUid, string ToFolder, uint ToUid);

/// <summary>
/// Reads new emails of an Outlook folder and hands them to <see cref="MailProcessor"/>.
/// </summary>
public sealed class OutlookSearchService(OutlookSession session, AccountRepository accounts, DocumentCacheRepository cache)
    : IMailFolderSearch
{
    private MailProcessor? _processor;
    private readonly List<OutlookRelocation> _relocations = [];

    /// <summary>
    /// Emails of the last search that were already processed in another folder; the result list must follow.
    /// </summary>
    public IReadOnlyList<OutlookRelocation> Relocations => _relocations;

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
        [EnumeratorCancellation] CancellationToken cancellationToken = default,
        ManualDecisionIndex? manualDecisions = null)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(classifier);
        ArgumentException.ThrowIfNullOrWhiteSpace(folderName);

        _processor = null;
        _relocations.Clear();
        progress?.Report($"Prüfe Outlook-Ordner \"{folderName}\"...");

        var rows = session.GetItemsWithAttachments(folderName);
        var selection = OutlookItemSelector.Select(rows, accounts.GetOutlookItemUids(account.Id, folderName), startAfterUid);

        // Stored before processing, so that an aborted search gives the same items the same numbers next time.
        if (selection.NewAssignments.Count > 0)
            accounts.AddOutlookItemUids(account.Id, folderName, selection.NewAssignments);
        accounts.SetOutlookItemMessageIds(
            account.Id, folderName, rows.Select(r => new KeyValuePair<string, string>(r.EntryId, r.MessageId)));

        progress?.Report($"{selection.Items.Count} neue E-Mails mit Anhängen in \"{folderName}\"...");

        var mails = new List<MailToProcess>(selection.Items.Count);
        foreach (var item in selection.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mails.Count % 25 == 0)
                progress?.Report($"Lese Anhänge in \"{folderName}\" ({mails.Count}/{selection.Items.Count})...");

            if (TakeOverProcessedCopy(accounts, cache, account.Id, folderName, item, out var relocation))
            {
                if (relocation is not null)
                    _relocations.Add(relocation);

                // Without attachments the email only advances the search state.
                mails.Add(new MailToProcess(item.Uid, item.Row.Sender, item.Row.Subject, item.Row.ReceivedTime, []));
                continue;
            }

            mails.Add(ToMail(folderName, item));
        }

        var processor = new MailProcessor(classifier, classificationRules, manualDecisions: manualDecisions);
        _processor = processor;

        await foreach (var document in processor.ProcessAsync(account.Id, mails, progress, cancellationToken))
            yield return document with { Folder = folderName };

        progress?.Report($"Konto \"{account.DisplayName}\", Ordner \"{folderName}\" abgeschlossen – {processor.MailsWithAttachments} E-Mails mit Anhängen geprüft.");
    }

    /// <summary>
    /// An email moved or copied in Outlook gets a new EntryID and looks new. If an item with the same
    /// Internet message ID was already processed, the email is not processed again: its cached documents
    /// move to the new folder and number, keeping classification, exclusion and export date.
    /// <paramref name="relocation"/> is <c>null</c> if there were no documents to move.
    /// </summary>
    public static bool TakeOverProcessedCopy(
        AccountRepository accounts,
        DocumentCacheRepository cache,
        int accountId,
        string folderName,
        OutlookItemToProcess item,
        out OutlookRelocation? relocation)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(item);

        relocation = null;
        if (string.IsNullOrEmpty(item.Row.MessageId))
            return false;

        var processed = accounts.FindProcessedOutlookItems(accountId, item.Row.MessageId, item.Row.EntryId);
        if (processed.Count == 0)
            return false;

        foreach (var (folder, uid) in processed)
        {
            if (cache.MoveDocuments(accountId, folder, uid, folderName, item.Uid) > 0)
            {
                relocation = new OutlookRelocation(folder, uid, folderName, item.Uid);
                break;
            }
        }

        return true;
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
    /// The charset of an Outlook attachment is unknown, so <see cref="AttachmentTextExtractor"/> detects it.
    /// </summary>
    public static MimePart? ToMimePart(byte[]? data) =>
        data is null ? null : new MimePart { Content = new MimeContent(new MemoryStream(data)) };
}
