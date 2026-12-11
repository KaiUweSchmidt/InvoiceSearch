using InvoiceSearch.Data;
using InvoiceSearch.Models;
using Microsoft.Data.Sqlite;

namespace InvoiceSearch.Tests.Data;

public class SqliteDatabaseTests : IDisposable
{
    private readonly SqliteConnection _connection = SqliteDatabase.Open(":memory:");

    public void Dispose() => _connection.Dispose();

    private long Count(string table)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)cmd.ExecuteScalar()!;
    }

    private int AddAccountWithDependentRows(AccountRepository accounts, DocumentCacheRepository cache)
    {
        accounts.Add(new EmailAccount
        {
            DisplayName = "Test",
            EmailAddress = "test@example.com",
            ImapServer = "imap.example.com",
            Username = "user",
            EncryptedPassword = [0x01]
        });
        var id = accounts.GetAll()[0].Id;
        accounts.SetLastSearchedUid(id, "INBOX", 42);
        accounts.SetLastSearchedUid(id, "Archiv", 7);
        cache.SaveCachedDocument(new CachedDocument { AccountId = id, Uid = 42, AttachmentName = "a.pdf" });
        return id;
    }

    [Fact]
    public void WhenConnectionIsOpenedThenForeignKeysAreEnabled()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys";

        Assert.Equal(1L, cmd.ExecuteScalar());
    }

    [Fact]
    public void WhenAccountIsDeletedThenCachedDocumentsAndSearchStateAreRemoved()
    {
        using var accounts = new AccountRepository(_connection);
        using var cache = new DocumentCacheRepository(_connection);
        var id = AddAccountWithDependentRows(accounts, cache);

        accounts.Delete(id);

        Assert.Equal(0, Count("EmailAccounts"));
        Assert.Equal(0, Count("SearchState"));
        Assert.Equal(0, Count("FolderSearchState"));
        Assert.Equal(0, Count("AccountFolders"));
        Assert.Equal(0, Count("CachedDocuments"));
    }

    [Fact]
    public void WhenAccountRowIsDeletedDirectlyThenDependentRowsAreCascaded()
    {
        using var accounts = new AccountRepository(_connection);
        using var cache = new DocumentCacheRepository(_connection);
        AddAccountWithDependentRows(accounts, cache);

        using (var cmd = _connection.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM EmailAccounts";
            cmd.ExecuteNonQuery();
        }

        Assert.Equal(0, Count("SearchState"));
        Assert.Equal(0, Count("FolderSearchState"));
        Assert.Equal(0, Count("AccountFolders"));
        Assert.Equal(0, Count("CachedDocuments"));
    }

    [Fact]
    public void WhenDocumentReferencesMissingAccountThenSaveIsRejected()
    {
        using var accounts = new AccountRepository(_connection);
        using var cache = new DocumentCacheRepository(_connection);

        Assert.Throws<SqliteException>(() =>
            cache.SaveCachedDocument(new CachedDocument { AccountId = 99, Uid = 1, AttachmentName = "a.pdf" }));
    }
}
