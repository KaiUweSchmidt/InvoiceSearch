using InvoiceSearch.Data;
using InvoiceSearch.Models;
using MailKit;
using MailKit.Security;
using Microsoft.Data.Sqlite;

namespace InvoiceSearch.Services;

/// <summary>
/// An account whose search failed, with the reason to show to the user.
/// </summary>
public sealed record AccountFailure(string AccountName, string Reason);

/// <summary>
/// Searches all accounts, stores the documents found and advances the search state per folder.
/// An account that fails is skipped; only failures that affect every account abort the search.
/// The counters stay readable after an aborted run.
/// </summary>
public sealed class SearchWorkflow(
    AccountRepository accounts,
    DocumentCacheRepository cache,
    IInvoiceClassifier classifier,
    Func<EmailAccount, IMailAccountSession> openAccount,
    ITextEmbedder? embedder = null)
{
    private ManualDecisionIndex? _manualDecisions;

    private readonly List<string> _missingFolders = [];
    private readonly List<AccountFailure> _failedAccounts = [];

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

    /// <summary>Accounts that were not or only partly searched; the next search catches up.</summary>
    public IReadOnlyList<AccountFailure> FailedAccounts => _failedAccounts;

    /// <summary>The embedding model was unavailable; manual decisions were not compared with new documents.</summary>
    public bool SimilarityUnavailable => _manualDecisions?.IsUnavailable == true;

    public async Task RunAsync(
        IReadOnlyList<EmailAccount> accountsToSearch,
        IReadOnlyList<ClassificationRule> rules,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accountsToSearch);

        if (embedder is not null)
            _manualDecisions = await ManualDecisionIndex.LoadAsync(cache, embedder, progress, cancellationToken);

        foreach (var account in accountsToSearch)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (account.Type == AccountType.Outlook)
                progress?.Report($"Öffne Outlook-Profil \"{account.OutlookProfile}\"...");

            try
            {
                using var session = openAccount(account);
                foreach (var folder in session.Folders)
                    await SearchFolderAsync(account, folder, session.CreateFolderSearch(), rules, progress, cancellationToken);
            }
            catch (Exception ex) when (IsAccountFailure(ex) && !cancellationToken.IsCancellationRequested)
            {
                _failedAccounts.Add(new AccountFailure(account.DisplayName, GetReason(ex)));
                progress?.Report($"Konto \"{account.DisplayName}\" übersprungen: {GetReason(ex)}");
            }
        }
    }

    // Without the classifier or the own database no other account could be searched either.
    private static bool IsAccountFailure(Exception ex) => ex is not (ClassifierUnavailableException or SqliteException);

    private static string GetReason(Exception ex) => ex is AuthenticationException
        ? $"Anmeldung abgelehnt, bitte Benutzername und Passwort prüfen ({ex.Message})"
        : ex.Message;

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
                account, folder, classifier, rules, lastUid, uidValidity, progress, cancellationToken, _manualDecisions))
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
