using InvoiceSearch.Data;
using InvoiceSearch.Models;
using MailKit;

namespace InvoiceSearch.Services;

/// <summary>
/// Searches all accounts, stores the documents found and advances the search state per folder.
/// The counters stay readable after an aborted run.
/// </summary>
public sealed class SearchWorkflow(
    AccountRepository accounts,
    DocumentCacheRepository cache,
    IInvoiceClassifier classifier,
    Func<EmailAccount, IMailAccountSession> openAccount)
{
    private readonly List<string> _missingFolders = [];

    /// <summary>A document was stored.</summary>
    public event Action<InvoiceSearchResult>? DocumentStored;

    /// <summary>All cached documents of an account's folder were deleted because its UidValidity changed.</summary>
    public event Action<int, string>? FolderInvalidated;

    /// <summary>Cached documents of an account followed emails moved in Outlook.</summary>
    public event Action<int, IReadOnlyList<OutlookRelocation>>? DocumentsRelocated;

    public int InvoicesFound { get; private set; }

    public int UncheckedAttachments { get; private set; }

    public int PdfsWithoutText { get; private set; }

    public IReadOnlyList<string> MissingFolders => _missingFolders;

    public async Task RunAsync(
        IReadOnlyList<EmailAccount> accountsToSearch,
        IReadOnlyList<ClassificationRule> rules,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accountsToSearch);

        foreach (var account in accountsToSearch)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (account.Type == AccountType.Outlook)
                progress?.Report($"Öffne Outlook-Profil \"{account.OutlookProfile}\"...");

            using var session = openAccount(account);
            foreach (var folder in session.Folders)
                await SearchFolderAsync(account, folder, session.CreateFolderSearch(), rules, progress, cancellationToken);
        }
    }

    private async Task SearchFolderAsync(
        EmailAccount account,
        string folder,
        IMailFolderSearch search,
        IReadOnlyList<ClassificationRule> rules,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        var lastUid = accounts.GetLastSearchedUid(account.Id, folder);
        var uidValidity = accounts.GetUidValidity(account.Id, folder);
        var cacheInvalidated = false;

        // Must run before the first document of this search is saved, otherwise it would delete it.
        void InvalidateCacheIfUidValidityChanged()
        {
            if (!search.UidValidityChanged || cacheInvalidated)
                return;

            cache.InvalidateCache(account.Id, folder);
            cacheInvalidated = true;
            FolderInvalidated?.Invoke(account.Id, folder);
        }

        try
        {
            await foreach (var document in search.SearchAccountAsync(
                account, folder, classifier, rules, lastUid, uidValidity, progress, cancellationToken))
            {
                InvalidateCacheIfUidValidityChanged();
                cache.SaveCachedDocument(document);
                if (document.IsInvoice)
                    InvoicesFound++;
                DocumentStored?.Invoke(document.ToSearchResult());
            }
        }
        catch (FolderNotFoundException)
        {
            _missingFolders.Add($"{account.DisplayName}: {folder}");
        }
        finally
        {
            UncheckedAttachments += search.UncheckedAttachments;
            PdfsWithoutText += search.PdfsWithoutText;
            InvalidateCacheIfUidValidityChanged();

            if (search.Relocations.Count > 0)
                DocumentsRelocated?.Invoke(account.Id, search.Relocations);

            // Only emails whose attachments were all processed count; with a new UidValidity
            // the old UID is meaningless, so start from scratch if nothing was completed.
            if (search.LastProcessedUid.HasValue)
                accounts.SetLastSearchedUid(account.Id, folder, search.LastProcessedUid.Value);
            else if (search.UidValidityChanged)
                accounts.SetLastSearchedUid(account.Id, folder, 0);

            if (search.UidValidity.HasValue)
                accounts.SetUidValidity(account.Id, folder, search.UidValidity.Value);
        }
    }
}
