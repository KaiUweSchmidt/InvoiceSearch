using InvoiceSearch.Data;
using InvoiceSearch.Models;
using Microsoft.Data.Sqlite;

namespace InvoiceSearch.Tests.Data;

public class AccountRepositoryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AccountRepository _repo;

    public AccountRepositoryTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        // Enable foreign keys and create dependent tables that AccountRepository.Delete references
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            PRAGMA foreign_keys = ON;
            CREATE TABLE IF NOT EXISTS CachedDocuments (
                AccountId INTEGER NOT NULL,
                Uid INTEGER NOT NULL,
                AttachmentName TEXT NOT NULL,
                PRIMARY KEY (AccountId, Uid, AttachmentName)
            );
            """;
        cmd.ExecuteNonQuery();

        _repo = new AccountRepository(_connection);
    }

    public void Dispose()
    {
        _repo.Dispose();
        _connection.Dispose();
    }

    private static EmailAccount CreateAccount(int id = 0, string displayName = "Test") => new()
    {
        Id = id,
        DisplayName = displayName,
        EmailAddress = "test@example.com",
        ImapServer = "imap.example.com",
        ImapPort = 993,
        UseSsl = true,
        Username = "user",
        EncryptedPassword = [0x01, 0x02, 0x03]
    };

    [Fact]
    public void WhenNoAccountsAddedThenGetAllReturnsEmpty()
    {
        var accounts = _repo.GetAll();

        Assert.Empty(accounts);
    }

    [Fact]
    public void WhenAccountAddedThenGetAllReturnsIt()
    {
        _repo.Add(CreateAccount());

        var accounts = _repo.GetAll();

        Assert.Single(accounts);
        Assert.Equal("Test", accounts[0].DisplayName);
        Assert.Equal("test@example.com", accounts[0].EmailAddress);
        Assert.Equal("imap.example.com", accounts[0].ImapServer);
        Assert.Equal(993, accounts[0].ImapPort);
        Assert.True(accounts[0].UseSsl);
        Assert.Equal("user", accounts[0].Username);
        Assert.Equal(new byte[] { 0x01, 0x02, 0x03 }, accounts[0].EncryptedPassword);
    }

    [Fact]
    public void WhenMultipleAccountsAddedThenGetAllReturnsSortedByDisplayName()
    {
        _repo.Add(CreateAccount(displayName: "Zebra"));
        _repo.Add(CreateAccount(displayName: "Alpha"));

        var accounts = _repo.GetAll();

        Assert.Equal(2, accounts.Count);
        Assert.Equal("Alpha", accounts[0].DisplayName);
        Assert.Equal("Zebra", accounts[1].DisplayName);
    }

    [Fact]
    public void WhenAccountUpdatedThenChangesArePersisted()
    {
        _repo.Add(CreateAccount());
        var added = _repo.GetAll()[0];
        var updated = added with { DisplayName = "Updated", ImapPort = 143, UseSsl = false };

        _repo.Update(updated);
        var result = _repo.GetAll()[0];

        Assert.Equal("Updated", result.DisplayName);
        Assert.Equal(143, result.ImapPort);
        Assert.False(result.UseSsl);
    }

    [Fact]
    public void WhenAccountDeletedThenItIsRemoved()
    {
        _repo.Add(CreateAccount());
        var id = _repo.GetAll()[0].Id;

        _repo.Delete(id);

        Assert.Empty(_repo.GetAll());
    }

    [Fact]
    public void WhenAddCalledWithNullThenThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => _repo.Add(null!));
    }

    [Fact]
    public void WhenUpdateCalledWithNullThenThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => _repo.Update(null!));
    }

    [Fact]
    public void WhenNoSearchStateThenGetLastSearchedUidReturnsNull()
    {
        var uid = _repo.GetLastSearchedUid(1, "INBOX");

        Assert.Null(uid);
    }

    [Fact]
    public void WhenSearchStateSetThenGetLastSearchedUidReturnsValue()
    {
        _repo.Add(CreateAccount());
        var id = _repo.GetAll()[0].Id;
        _repo.SetLastSearchedUid(id, "INBOX", 42);

        var uid = _repo.GetLastSearchedUid(id, "INBOX");

        Assert.Equal(42u, uid);
    }

    [Fact]
    public void WhenSearchStateUpdatedThenNewValueIsReturned()
    {
        _repo.Add(CreateAccount());
        var id = _repo.GetAll()[0].Id;
        _repo.SetLastSearchedUid(id, "INBOX", 10);
        _repo.SetLastSearchedUid(id, "INBOX", 50);

        var uid = _repo.GetLastSearchedUid(id, "INBOX");

        Assert.Equal(50u, uid);
    }

    [Fact]
    public void WhenNoUidValidityThenGetUidValidityReturnsNull()
    {
        var validity = _repo.GetUidValidity(1, "INBOX");

        Assert.Null(validity);
    }

    [Fact]
    public void WhenUidValiditySetThenGetUidValidityReturnsValue()
    {
        _repo.Add(CreateAccount());
        var id = _repo.GetAll()[0].Id;
        _repo.SetUidValidity(id, "INBOX", 12345);

        var validity = _repo.GetUidValidity(id, "INBOX");

        Assert.Equal(12345u, validity);
    }

    [Fact]
    public void WhenUidValidityUpdatedThenNewValueIsReturned()
    {
        _repo.Add(CreateAccount());
        var id = _repo.GetAll()[0].Id;
        _repo.SetUidValidity(id, "INBOX", 100);
        _repo.SetUidValidity(id, "INBOX", 200);

        var validity = _repo.GetUidValidity(id, "INBOX");

        Assert.Equal(200u, validity);
    }

    [Fact]
    public void WhenConstructorCalledWithNullConnectionThenThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new AccountRepository(null!));
    }

    [Fact]
    public void WhenAccountHasNoFoldersChosenThenInboxIsDefault()
    {
        _repo.Add(CreateAccount() with { Folders = [] });

        Assert.Equal(["INBOX"], _repo.GetAll()[0].Folders);
    }

    [Fact]
    public void WhenFoldersAreSavedThenGetAllReturnsThem()
    {
        _repo.Add(CreateAccount() with { Folders = ["INBOX", "Archiv/Rechnungen"] });

        Assert.Equal(["Archiv/Rechnungen", "INBOX"], _repo.GetAll()[0].Folders.OrderBy(f => f, StringComparer.Ordinal));
    }

    [Fact]
    public void WhenFoldersAreUpdatedThenOldSelectionIsReplaced()
    {
        _repo.Add(CreateAccount() with { Folders = ["INBOX", "Archiv"] });
        var saved = _repo.GetAll()[0];

        _repo.Update(saved with { Folders = ["Regeln"] });

        Assert.Equal(["Regeln"], _repo.GetAll()[0].Folders);
    }

    [Fact]
    public void WhenAccountIsDeletedThenFolderRowsAreRemoved()
    {
        _repo.Add(CreateAccount() with { Folders = ["INBOX", "Archiv"] });
        var id = _repo.GetAll()[0].Id;
        _repo.SetLastSearchedUid(id, "Archiv", 5);

        _repo.Delete(id);

        Assert.Equal(0L, Count("AccountFolders"));
        Assert.Equal(0L, Count("FolderSearchState"));
    }

    [Fact]
    public void WhenSearchStateIsSetPerFolderThenFoldersAreIndependent()
    {
        _repo.Add(CreateAccount());
        var id = _repo.GetAll()[0].Id;

        _repo.SetLastSearchedUid(id, "INBOX", 10);
        _repo.SetLastSearchedUid(id, "Archiv", 99);
        _repo.SetUidValidity(id, "Archiv", 7);

        Assert.Equal(10u, _repo.GetLastSearchedUid(id, "INBOX"));
        Assert.Equal(99u, _repo.GetLastSearchedUid(id, "Archiv"));
        Assert.Null(_repo.GetUidValidity(id, "INBOX"));
        Assert.Equal(7u, _repo.GetUidValidity(id, "Archiv"));
        Assert.Null(_repo.GetLastSearchedUid(id, "Anderer"));
    }

    [Fact]
    public void WhenDatabaseHasPerAccountSearchStateThenItBecomesTheInboxState()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE EmailAccounts (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    DisplayName TEXT NOT NULL,
                    EmailAddress TEXT NOT NULL,
                    ImapServer TEXT NOT NULL,
                    ImapPort INTEGER NOT NULL DEFAULT 993,
                    UseSsl INTEGER NOT NULL DEFAULT 1,
                    Username TEXT NOT NULL,
                    EncryptedPassword BLOB NOT NULL
                );
                CREATE TABLE SearchState (
                    AccountId INTEGER PRIMARY KEY,
                    LastSearchedUid INTEGER NOT NULL DEFAULT 0,
                    UidValidity INTEGER NOT NULL DEFAULT 0,
                    FOREIGN KEY (AccountId) REFERENCES EmailAccounts(Id) ON DELETE CASCADE
                );
                INSERT INTO EmailAccounts (Id, DisplayName, EmailAddress, ImapServer, Username, EncryptedPassword)
                VALUES (1, 'Alt', 'a@example.com', 'imap.example.com', 'user', X'01');
                INSERT INTO SearchState (AccountId, LastSearchedUid, UidValidity) VALUES (1, 123, 456);
                """;
            cmd.ExecuteNonQuery();
        }

        using var repo = new AccountRepository(connection);

        Assert.Equal(123u, repo.GetLastSearchedUid(1, "INBOX"));
        Assert.Equal(456u, repo.GetUidValidity(1, "INBOX"));
        Assert.Null(repo.GetLastSearchedUid(1, "Archiv"));
        Assert.Equal(["INBOX"], repo.GetAll()[0].Folders);

        // A second start must not overwrite newer state with the old per-account value.
        repo.SetLastSearchedUid(1, "INBOX", 200);
        using var again = new AccountRepository(connection);
        Assert.Equal(200u, again.GetLastSearchedUid(1, "INBOX"));
    }

    [Fact]
    public void WhenDatabaseHasAccountsWithoutTypeThenTheyBecomeImapAccounts()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE EmailAccounts (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    DisplayName TEXT NOT NULL,
                    EmailAddress TEXT NOT NULL,
                    ImapServer TEXT NOT NULL,
                    ImapPort INTEGER NOT NULL DEFAULT 993,
                    UseSsl INTEGER NOT NULL DEFAULT 1,
                    Username TEXT NOT NULL,
                    EncryptedPassword BLOB NOT NULL
                );
                INSERT INTO EmailAccounts (Id, DisplayName, EmailAddress, ImapServer, Username, EncryptedPassword)
                VALUES (1, 'Alt', 'a@example.com', 'imap.example.com', 'user', X'01');
                """;
            cmd.ExecuteNonQuery();
        }

        using var repo = new AccountRepository(connection);
        var account = Assert.Single(repo.GetAll());

        Assert.Equal(AccountType.Imap, account.Type);
        Assert.Equal(string.Empty, account.OutlookProfile);
        Assert.Equal("imap.example.com", account.ImapServer);
        Assert.Empty(account.ExcludedFolders);
    }

    [Fact]
    public void WhenOutlookAccountIsSavedThenTypeProfileAndExcludedFoldersAreReturned()
    {
        _repo.Add(new EmailAccount
        {
            Type = AccountType.Outlook,
            DisplayName = "Outlook",
            OutlookProfile = "o365",
            Folders = [],
            ExcludedFolders = [@"\\a@example.com\Posteingang\Privat", @"\\Archiv\Alt"]
        });

        var account = Assert.Single(_repo.GetAll());

        Assert.Equal(AccountType.Outlook, account.Type);
        Assert.Equal("o365", account.OutlookProfile);
        Assert.Equal([@"\\a@example.com\Posteingang\Privat", @"\\Archiv\Alt"], account.ExcludedFolders.Order());
    }

    [Fact]
    public void WhenOutlookAccountIsUpdatedThenExcludedFoldersAreReplaced()
    {
        _repo.Add(new EmailAccount { Type = AccountType.Outlook, OutlookProfile = "o365", ExcludedFolders = [@"\\x\A"] });
        var account = _repo.GetAll()[0];

        _repo.Update(account with { ExcludedFolders = [@"\\x\B"] });

        Assert.Equal([@"\\x\B"], _repo.GetAll()[0].ExcludedFolders);
    }

    [Fact]
    public void WhenOutlookItemUidsAreAddedThenTheyAreReturnedPerFolder()
    {
        _repo.Add(CreateAccount());
        var id = _repo.GetAll()[0].Id;

        _repo.AddOutlookItemUids(id, @"\\x\Posteingang", [new("AAA", 1), new("BBB", 2)]);
        _repo.AddOutlookItemUids(id, @"\\x\Archiv", [new("AAA", 1)]);

        var inbox = _repo.GetOutlookItemUids(id, @"\\x\Posteingang");
        Assert.Equal(2, inbox.Count);
        Assert.Equal(2u, inbox["BBB"]);
        Assert.Single(_repo.GetOutlookItemUids(id, @"\\x\Archiv"));
        Assert.Empty(_repo.GetOutlookItemUids(id, @"\\x\Anderer"));
    }

    [Fact]
    public void WhenOutlookAccountIsDeletedThenItemsAndExcludedFoldersAreRemoved()
    {
        _repo.Add(new EmailAccount { Type = AccountType.Outlook, OutlookProfile = "o365", ExcludedFolders = [@"\\x\A"] });
        var id = _repo.GetAll()[0].Id;
        _repo.AddOutlookItemUids(id, @"\\x\B", [new("AAA", 1)]);

        _repo.Delete(id);

        Assert.Equal(0L, Count("OutlookItems"));
        Assert.Equal(0L, Count("AccountExcludedFolders"));
    }

    [Fact]
    public void WhenOutlookItemsTableHasNoMessageIdThenColumnIsAddedAndItemsAreKept()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE OutlookItems (
                    AccountId INTEGER NOT NULL, Folder TEXT NOT NULL, EntryId TEXT NOT NULL, Uid INTEGER NOT NULL,
                    PRIMARY KEY (AccountId, Folder, EntryId));
                INSERT INTO OutlookItems VALUES (1, 'A', 'AAA', 5);
                """;
            cmd.ExecuteNonQuery();
        }

        using var repo = new AccountRepository(connection);
        repo.SetOutlookItemMessageIds(1, "A", [new("AAA", "<m1@example.com>")]);

        Assert.Equal(5u, repo.GetOutlookItemUids(1, "A")["AAA"]);
        using var check = connection.CreateCommand();
        check.CommandText = "SELECT MessageId FROM OutlookItems";
        Assert.Equal("<m1@example.com>", check.ExecuteScalar());
    }

    [Fact]
    public void WhenMessageIdIsAlreadyStoredThenItIsNotOverwritten()
    {
        _repo.Add(CreateAccount());
        var id = _repo.GetAll()[0].Id;
        _repo.AddOutlookItemUids(id, "A", [new("AAA", 1)]);
        _repo.SetLastSearchedUid(id, "A", 1);

        _repo.SetOutlookItemMessageIds(id, "A", [new("AAA", "<m1@example.com>")]);
        _repo.SetOutlookItemMessageIds(id, "A", [new("AAA", "<anders@example.com>")]);

        Assert.Single(_repo.FindProcessedOutlookItems(id, "<m1@example.com>", "BBB"));
    }

    [Fact]
    public void WhenSameMessageWasProcessedInAnotherFolderThenItIsFound()
    {
        _repo.Add(CreateAccount());
        var id = _repo.GetAll()[0].Id;
        _repo.AddOutlookItemUids(id, "A", [new("AAA", 1), new("CCC", 2)]);
        _repo.SetOutlookItemMessageIds(id, "A", [new("AAA", "<m1@example.com>"), new("CCC", "<m2@example.com>")]);
        _repo.SetLastSearchedUid(id, "A", 1);
        _repo.AddOutlookItemUids(id, "B", [new("BBB", 1)]);
        _repo.SetOutlookItemMessageIds(id, "B", [new("BBB", "<m1@example.com>")]);

        Assert.Equal([("A", 1u)], _repo.FindProcessedOutlookItems(id, "<m1@example.com>", "BBB"));
        // Not completed yet (number above the search state) or the item itself: not a processed copy.
        Assert.Empty(_repo.FindProcessedOutlookItems(id, "<m2@example.com>", "DDD"));
        Assert.Empty(_repo.FindProcessedOutlookItems(id, "<m1@example.com>", "AAA"));
        Assert.Empty(_repo.FindProcessedOutlookItems(id + 1, "<m1@example.com>", "BBB"));
    }

    private long Count(string table)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)cmd.ExecuteScalar()!;
    }
}
