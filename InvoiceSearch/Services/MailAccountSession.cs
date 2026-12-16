using InvoiceSearch.Data;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// An account opened for a search: the folders to search and how to search them.
/// </summary>
public interface IMailAccountSession : IDisposable
{
    IReadOnlyList<string> Folders { get; }

    IMailFolderSearch CreateFolderSearch();
}

public static class MailAccountSession
{
    /// <summary>
    /// Opens an account. For Outlook this starts or attaches to Outlook, so the session must be used on
    /// the calling thread.
    /// </summary>
    public static IMailAccountSession Open(EmailAccount account, AccountRepository accounts, DocumentCacheRepository cache)
    {
        ArgumentNullException.ThrowIfNull(account);
        return account.Type == AccountType.Outlook
            ? new OutlookAccountSession(account, accounts, cache)
            : new ImapAccountSession(account);
    }

    private sealed class ImapAccountSession(EmailAccount account) : IMailAccountSession
    {
        public IReadOnlyList<string> Folders => account.Folders;

        public IMailFolderSearch CreateFolderSearch() => new MailSearchService();

        public void Dispose()
        {
        }
    }

    private sealed class OutlookAccountSession : IMailAccountSession
    {
        private readonly OutlookSession _outlook;
        private readonly AccountRepository _accounts;
        private readonly DocumentCacheRepository _cache;

        public OutlookAccountSession(EmailAccount account, AccountRepository accounts, DocumentCacheRepository cache)
        {
            _accounts = accounts;
            _cache = cache;
            _outlook = OutlookSession.Open(account.OutlookProfile);
            try
            {
                Folders = OutlookFolders.SelectForSearch(_outlook.GetMailFolders().Select(f => f.Path), account.ExcludedFolders);
            }
            catch
            {
                _outlook.Dispose();
                throw;
            }
        }

        public IReadOnlyList<string> Folders { get; }

        public IMailFolderSearch CreateFolderSearch() => new OutlookSearchService(_outlook, _accounts, _cache);

        public void Dispose() => _outlook.Dispose();
    }
}
