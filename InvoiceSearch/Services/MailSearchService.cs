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
public sealed class MailSearchService : IMailFolderSearch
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
    /// Gets the UidValidity of the searched folder after opening.
    /// </summary>
    public uint? UidValidity { get; private set; }

    /// <summary>
    /// Indicates whether the UidValidity changed compared to the expected value.
    /// </summary>
    public bool UidValidityChanged { get; private set; }

    public IReadOnlyList<OutlookRelocation> Relocations => [];

    /// <summary>
    /// Searches one folder of the given account and returns every supported attachment, invoice or not.
    /// Supports incremental search via <paramref name="startAfterUid"/>, which fetches only newer emails,
    /// and automatic UidValidity change detection via <paramref name="expectedUidValidity"/>.
    /// </summary>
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
        UidValidityChanged = false;
        var password = CredentialProtector.Unprotect(account.EncryptedPassword);

        using var client = new ImapClient();
        var socketOptions = account.UseSsl
            ? SecureSocketOptions.SslOnConnect
            : SecureSocketOptions.StartTlsWhenAvailable;

        progress?.Report($"Verbinde mit {account.ImapServer}...");
        await client.ConnectAsync(account.ImapServer, account.ImapPort, socketOptions, cancellationToken);
        await client.AuthenticateAsync(account.Username, password, cancellationToken);

        var folder = await client.GetFolderAsync(folderName, cancellationToken);
        await folder.OpenAsync(FolderAccess.ReadOnly, cancellationToken);

        UidValidity = folder.UidValidity;

        if (expectedUidValidity.HasValue && folder.UidValidity != expectedUidValidity.Value)
        {
            UidValidityChanged = true;
            startAfterUid = null;
            progress?.Report($"UidValidity von \"{folderName}\" geändert – suche alle E-Mails neu...");
        }

        var fetchItems = MessageSummaryItems.UniqueId
                       | MessageSummaryItems.Envelope
                       | MessageSummaryItems.BodyStructure;

        IList<IMessageSummary> summaries;
        if (startAfterUid.HasValue)
        {
            progress?.Report($"Prüfe \"{folderName}\" auf neue E-Mails...");
            summaries = startAfterUid.Value == uint.MaxValue
                ? []
                : [.. UidFilter.OnlyNewer(
                    await folder.FetchAsync(
                        new UniqueIdRange(new UniqueId(startAfterUid.Value + 1), UniqueId.MaxValue),
                        fetchItems, cancellationToken),
                    s => s.UniqueId.Id, startAfterUid)];
            progress?.Report($"{summaries.Count} neue E-Mails in \"{folderName}\" seit letzter Suche...");
        }
        else
        {
            progress?.Report($"Lade Nachrichtenübersicht von \"{folderName}\" ({folder.Count} E-Mails)...");
            summaries = await folder.FetchAsync(0, -1, fetchItems, cancellationToken);
            progress?.Report($"{summaries.Count} E-Mails geladen...");
        }

        var processor = new MailProcessor(classifier, classificationRules, manualDecisions: manualDecisions);
        _processor = processor;
        var mails = summaries.Select(summary => ToMail(folder, summary)).ToList();

        await foreach (var document in processor.ProcessAsync(account.Id, mails, progress, cancellationToken))
            yield return document with { Folder = folderName };

        await client.DisconnectAsync(quit: true, cancellationToken);
        progress?.Report($"Konto \"{account.DisplayName}\", Ordner \"{folderName}\" abgeschlossen – {processor.MailsWithAttachments} E-Mails mit Anhängen geprüft.");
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