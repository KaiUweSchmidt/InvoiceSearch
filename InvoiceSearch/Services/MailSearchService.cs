using System.Runtime.CompilerServices;
using InvoiceSearch.Models;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using MimeKit;

namespace InvoiceSearch.Services;

/// <summary>
/// Fetches new emails of an account via IMAP and hands them to <see cref="MailProcessor"/>.
/// </summary>
public sealed class MailSearchService
{
    private MailProcessor? _processor;

    /// <summary>
    /// Gets the highest UID of the last search call whose attachments were all processed. After a
    /// classifier outage it stays at the last complete email, so the rest is searched again next time.
    /// </summary>
    public uint? LastProcessedUid => _processor?.LastCompletedUid;

    /// <summary>
    /// Gets the number of attachments of the last search call that could not be checked.
    /// </summary>
    public int UncheckedAttachments => _processor?.UncheckedAttachments ?? 0;

    /// <summary>
    /// Gets the number of PDFs without a text layer skipped during the last search call.
    /// </summary>
    public int PdfsWithoutText => _processor?.PdfsWithoutText ?? 0;

    /// <summary>
    /// Gets the UidValidity of the inbox after opening.
    /// </summary>
    public uint? UidValidity { get; private set; }

    /// <summary>
    /// Indicates whether the UidValidity changed compared to the expected value.
    /// </summary>
    public bool UidValidityChanged { get; private set; }

    /// <summary>
    /// Searches the INBOX of the given account and returns every supported attachment, invoice or not.
    /// Supports incremental search via <paramref name="startAfterUid"/> and
    /// automatic UidValidity change detection via <paramref name="expectedUidValidity"/>.
    /// </summary>
    public async IAsyncEnumerable<CachedDocument> SearchAccountAsync(
        EmailAccount account,
        IInvoiceClassifier classifier,
        IReadOnlyList<ClassificationRule>? classificationRules = null,
        uint? startAfterUid = null,
        uint? expectedUidValidity = null,
        IProgress<string>? progress = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(classifier);

        _processor = null;
        UidValidityChanged = false;
        var password = CredentialProtector.Unprotect(account.EncryptedPassword);

        using var client = new ImapClient();
        var socketOptions = account.UseSsl
            ? SecureSocketOptions.SslOnConnect
            : SecureSocketOptions.StartTlsWhenAvailable;

        progress?.Report($"Verbinde mit {account.ImapServer}...");
        await client.ConnectAsync(account.ImapServer, account.ImapPort, socketOptions, cancellationToken);
        await client.AuthenticateAsync(account.Username, password, cancellationToken);

        var inbox = client.Inbox;
        await inbox.OpenAsync(FolderAccess.ReadOnly, cancellationToken);

        UidValidity = inbox.UidValidity;

        if (expectedUidValidity.HasValue && inbox.UidValidity != expectedUidValidity.Value)
        {
            UidValidityChanged = true;
            startAfterUid = null;
            progress?.Report("UidValidity geändert – suche alle E-Mails neu...");
        }

        var fetchItems = MessageSummaryItems.UniqueId
                       | MessageSummaryItems.Envelope
                       | MessageSummaryItems.BodyStructure;

        progress?.Report($"Lade Nachrichtenübersicht ({inbox.Count} E-Mails)...");
        var allSummaries = await inbox.FetchAsync(0, -1, fetchItems, cancellationToken);

        IList<IMessageSummary> summaries = startAfterUid.HasValue
            ? [.. allSummaries.Where(s => s.UniqueId.Id > startAfterUid.Value)]
            : allSummaries;

        progress?.Report(startAfterUid.HasValue
            ? $"{summaries.Count} neue E-Mails seit letzter Suche..."
            : $"{summaries.Count} E-Mails geladen...");

        var processor = new MailProcessor(classifier, classificationRules);
        _processor = processor;
        var mails = summaries.Select(summary => ToMail(inbox, summary)).ToList();

        await foreach (var document in processor.ProcessAsync(account.Id, mails, progress, cancellationToken))
            yield return document;

        await client.DisconnectAsync(quit: true, cancellationToken);
        progress?.Report($"Konto \"{account.DisplayName}\" abgeschlossen – {processor.MailsWithAttachments} E-Mails mit Anhängen geprüft.");
    }

    private static MailToProcess ToMail(IMailFolder folder, IMessageSummary summary)
    {
        var fromAddress = summary.Envelope?.From?.Mailboxes.FirstOrDefault();
        var from = fromAddress is not null
            ? (string.IsNullOrEmpty(fromAddress.Name) ? fromAddress.Address : $"{fromAddress.Name} <{fromAddress.Address}>")
            : string.Empty;

        var attachments = summary.Attachments
            .Where(part => AttachmentTextExtractor.IsSupported(part.FileName))
            .Select(part => new AttachmentSource(
                part.FileName!,
                async ct => await folder.GetBodyPartAsync(summary.UniqueId, part, ct) as MimePart))
            .ToList();

        return new MailToProcess(
            summary.UniqueId.Id,
            from,
            summary.Envelope?.Subject ?? string.Empty,
            summary.Envelope?.Date?.LocalDateTime ?? DateTime.MinValue,
            attachments);
    }
}