using InvoiceSearch.Data;
using InvoiceSearch.Models;
using Microsoft.Data.Sqlite;

namespace InvoiceSearch.Tests.Data;

public class DocumentCacheRepositoryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DocumentCacheRepository _repo;

    public DocumentCacheRepositoryTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        // DocumentCacheRepository needs the EmailAccounts table for foreign key
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS EmailAccounts (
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
            VALUES (1, 'Test', 'test@example.com', 'imap.example.com', 'user', X'01');
            """;
        cmd.ExecuteNonQuery();

        _repo = new DocumentCacheRepository(_connection);
    }

    public void Dispose()
    {
        _repo.Dispose();
        _connection.Dispose();
    }

    private static CachedDocument CreateDoc(uint uid = 1, string attachmentName = "invoice.pdf") => new()
    {
        AccountId = 1,
        Uid = uid,
        AttachmentName = attachmentName,
        DocumentText = "Invoice text content",
        AttachmentData = [0xFF, 0xD8],
        From = "sender@example.com",
        ReceivedDate = new DateTime(2024, 6, 15, 10, 0, 0, DateTimeKind.Utc),
        Subject = "Your Invoice",
        InvoiceAmount = 199.99m,
        InvoiceDate = "2024-06-15",
        InvoiceIssuer = "ACME GmbH"
    };

    [Fact]
    public void WhenNoCachedDocumentsThenGetAllCachedResultsReturnsEmpty()
    {
        var results = _repo.GetAllCachedResults();

        Assert.Empty(results);
    }

    [Fact]
    public void WhenDocumentSavedThenGetAllCachedResultsReturnsIt()
    {
        _repo.SaveCachedDocument(CreateDoc());

        var results = _repo.GetAllCachedResults();

        Assert.Single(results);
        Assert.Equal(1, results[0].AccountId);
        Assert.Equal(1u, results[0].Uid);
        Assert.Equal("sender@example.com", results[0].From);
        Assert.Equal("Your Invoice", results[0].Subject);
        Assert.Equal("invoice.pdf", results[0].AttachmentName);
        Assert.Equal(199.99m, results[0].InvoiceAmount);
        Assert.Equal("2024-06-15", results[0].InvoiceDate);
        Assert.Equal("ACME GmbH", results[0].InvoiceIssuer);
        Assert.False(results[0].IsExcluded);
        Assert.Null(results[0].ExportedDate);
    }

    [Fact]
    public void WhenDocumentSavedTwiceThenUpsertUpdatesFields()
    {
        _repo.SaveCachedDocument(CreateDoc());
        _repo.SaveCachedDocument(CreateDoc() with { InvoiceAmount = 300m, InvoiceIssuer = "New Corp" });

        var results = _repo.GetAllCachedResults();

        Assert.Single(results);
        Assert.Equal(300m, results[0].InvoiceAmount);
        Assert.Equal("New Corp", results[0].InvoiceIssuer);
    }

    [Fact]
    public void WhenGetDocumentTextCalledThenReturnsStoredText()
    {
        _repo.SaveCachedDocument(CreateDoc());

        var text = _repo.GetDocumentText(1, "INBOX", 1, "invoice.pdf");

        Assert.Equal("Invoice text content", text);
    }

    [Fact]
    public void WhenGetDocumentTextCalledForNonExistentThenReturnsNull()
    {
        var text = _repo.GetDocumentText(1, "INBOX", 999, "missing.pdf");

        Assert.Null(text);
    }

    [Fact]
    public void WhenGetAttachmentDataCalledThenReturnsStoredBytes()
    {
        _repo.SaveCachedDocument(CreateDoc());

        var data = _repo.GetAttachmentData(1, "INBOX", 1, "invoice.pdf");

        Assert.Equal(new byte[] { 0xFF, 0xD8 }, data);
    }

    [Fact]
    public void WhenGetAttachmentDataCalledForNonExistentThenReturnsNull()
    {
        var data = _repo.GetAttachmentData(1, "INBOX", 999, "missing.pdf");

        Assert.Null(data);
    }

    [Fact]
    public void WhenUpdateClassificationCalledThenFieldsAreUpdated()
    {
        _repo.SaveCachedDocument(CreateDoc());

        _repo.UpdateClassification(1, "INBOX", 1, "invoice.pdf", true, 500m, "2025-01-01", "New Issuer", null, "RE-2025-1");
        var results = _repo.GetAllCachedResults();

        Assert.Equal(500m, results[0].InvoiceAmount);
        Assert.Equal("2025-01-01", results[0].InvoiceDate);
        Assert.Equal("New Issuer", results[0].InvoiceIssuer);
        Assert.Equal("RE-2025-1", results[0].InvoiceNumber);
    }

    [Fact]
    public void WhenUpdateClassificationWithNullsThenFieldsAreCleared()
    {
        _repo.SaveCachedDocument(CreateDoc());

        _repo.UpdateClassification(1, "INBOX", 1, "invoice.pdf", true, null, null, null, null, null);
        var results = _repo.GetAllCachedResults();

        Assert.Null(results[0].InvoiceAmount);
        Assert.Null(results[0].InvoiceDate);
        Assert.Null(results[0].InvoiceIssuer);
        Assert.Null(results[0].InvoiceNumber);
    }


    [Fact]
    public void WhenSetExcludedCalledThenIsExcludedIsUpdated()
    {
        _repo.SaveCachedDocument(CreateDoc());

        _repo.SetExcluded(1, "INBOX", 1, "invoice.pdf", true);
        var results = _repo.GetAllCachedResults();

        Assert.True(results[0].IsExcluded);
    }

    [Fact]
    public void WhenSetExcludedToFalseCalledThenIsExcludedIsCleared()
    {
        _repo.SaveCachedDocument(CreateDoc() with { IsExcluded = true });
        _repo.SetExcluded(1, "INBOX", 1, "invoice.pdf", false);

        var results = _repo.GetAllCachedResults();

        Assert.False(results[0].IsExcluded);
    }

    [Fact]
    public void WhenSetExportedDateCalledThenExportedDateIsSet()
    {
        _repo.SaveCachedDocument(CreateDoc());
        var exportDate = new DateTime(2024, 7, 1, 12, 0, 0, DateTimeKind.Utc);

        _repo.SetExportedDate(1, "INBOX", 1, "invoice.pdf", exportDate);
        var results = _repo.GetAllCachedResults();

        Assert.NotNull(results[0].ExportedDate);
    }

    [Fact]
    public void WhenInvalidateCacheCalledThenAllDocumentsForAccountAreDeleted()
    {
        _repo.SaveCachedDocument(CreateDoc(uid: 1));
        _repo.SaveCachedDocument(CreateDoc(uid: 2));

        _repo.InvalidateCache(1, "INBOX");

        Assert.Empty(_repo.GetAllCachedResults());
    }

    [Fact]
    public void WhenSaveCalledWithNullThenThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => _repo.SaveCachedDocument(null!));
    }

    [Fact]
    public void WhenConstructorCalledWithNullConnectionThenThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new DocumentCacheRepository(null!));
    }

    [Fact]
    public void WhenMultipleDocumentsSavedThenResultsAreOrderedByDateDescending()
    {
        _repo.SaveCachedDocument(CreateDoc(uid: 1) with
        {
            ReceivedDate = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        });
        _repo.SaveCachedDocument(CreateDoc(uid: 2) with
        {
            ReceivedDate = new DateTime(2024, 12, 1, 0, 0, 0, DateTimeKind.Utc)
        });

        var results = _repo.GetAllCachedResults();

        Assert.Equal(2, results.Count);
        Assert.True(results[0].ReceivedDate > results[1].ReceivedDate);
    }

    [Fact]
    public void WhenDocumentSavedWithNullOptionalFieldsThenNullsArePersisted()
    {
        _repo.SaveCachedDocument(CreateDoc() with
        {
            InvoiceAmount = null,
            InvoiceDate = null,
            InvoiceIssuer = null
        });

        var results = _repo.GetAllCachedResults();

        Assert.Single(results);
        Assert.Null(results[0].InvoiceAmount);
        Assert.Null(results[0].InvoiceDate);
        Assert.Null(results[0].InvoiceIssuer);
        Assert.Null(results[0].MatchedRule);
    }

    [Fact]
    public void WhenDocumentSavedWithMatchedRuleThenRuleIsReturned()
    {
        _repo.SaveCachedDocument(CreateDoc() with { MatchedRule = "Telekom" });

        Assert.Equal("Telekom", _repo.GetAllCachedResults()[0].MatchedRule);
    }

    [Fact]
    public void WhenUpdateClassificationCalledWithMatchedRuleThenRuleIsReplaced()
    {
        _repo.SaveCachedDocument(CreateDoc() with { MatchedRule = "Alt" });

        _repo.UpdateClassification(1, "INBOX", 1, "invoice.pdf", true, 10m, "2024-01-01", "X", "Neu", null);
        Assert.Equal("Neu", _repo.GetAllCachedResults()[0].MatchedRule);

        _repo.UpdateClassification(1, "INBOX", 1, "invoice.pdf", true, 10m, "2024-01-01", "X", null, null);
        Assert.Null(_repo.GetAllCachedResults()[0].MatchedRule);
    }

    [Fact]
    public void WhenTableHasOldSchemaThenMatchedRuleColumnIsAddedAndRowsAreKept()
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
                VALUES (1, 'Test', 'test@example.com', 'imap.example.com', 'user', X'01');
                CREATE TABLE CachedDocuments (
                    AccountId INTEGER NOT NULL,
                    Uid INTEGER NOT NULL,
                    AttachmentName TEXT NOT NULL,
                    DocumentText TEXT NOT NULL,
                    AttachmentData BLOB NOT NULL DEFAULT X'',
                    "From" TEXT NOT NULL DEFAULT '',
                    ReceivedDate TEXT NOT NULL DEFAULT '',
                    Subject TEXT NOT NULL DEFAULT '',
                    InvoiceAmount REAL,
                    InvoiceDate TEXT,
                    InvoiceIssuer TEXT,
                    IsExcluded INTEGER NOT NULL DEFAULT 0,
                    ExportedDate TEXT,
                    PRIMARY KEY (AccountId, Uid, AttachmentName)
                );
                INSERT INTO CachedDocuments (AccountId, Uid, AttachmentName, DocumentText, InvoiceIssuer)
                VALUES (1, 7, 'alt.pdf', 'Alter Text', 'Alt GmbH');
                """;
            cmd.ExecuteNonQuery();
        }

        using var repo = new DocumentCacheRepository(connection);
        var results = repo.GetAllCachedResults();

        Assert.Single(results);
        Assert.Equal("Alt GmbH", results[0].InvoiceIssuer);
        Assert.Null(results[0].MatchedRule);

        repo.SaveCachedDocument(CreateDoc() with { MatchedRule = "Neu" });
        Assert.Contains(repo.GetAllCachedResults(), r => r.MatchedRule == "Neu");
    }

    [Fact]
    public void WhenTableLacksClassificationColumnsThenExistingRowsBecomeInvoices()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE CachedDocuments (
                    AccountId INTEGER NOT NULL,
                    Uid INTEGER NOT NULL,
                    AttachmentName TEXT NOT NULL,
                    DocumentText TEXT NOT NULL,
                    AttachmentData BLOB NOT NULL DEFAULT X'',
                    "From" TEXT NOT NULL DEFAULT '',
                    ReceivedDate TEXT NOT NULL DEFAULT '',
                    Subject TEXT NOT NULL DEFAULT '',
                    InvoiceAmount REAL,
                    InvoiceDate TEXT,
                    InvoiceIssuer TEXT,
                    IsExcluded INTEGER NOT NULL DEFAULT 0,
                    ExportedDate TEXT,
                    MatchedRule TEXT,
                    PRIMARY KEY (AccountId, Uid, AttachmentName)
                );
                INSERT INTO CachedDocuments (AccountId, Uid, AttachmentName, DocumentText, IsExcluded, MatchedRule)
                VALUES (1, 7, 'alt.pdf', 'Alter Text', 1, 'Regel');
                """;
            cmd.ExecuteNonQuery();
        }

        using var repo = new DocumentCacheRepository(connection);
        var result = Assert.Single(repo.GetAllCachedResults());

        Assert.True(result.IsInvoice);
        Assert.False(result.ClassifiedManually);
        Assert.True(result.IsExcluded);
        Assert.Equal("Regel", result.MatchedRule);
        Assert.Equal("Alter Text", repo.GetDocumentText(1, "INBOX", 7, "alt.pdf"));
    }

    [Fact]
    public void WhenNonInvoiceIsSavedThenIsInvoiceAndMatchedRuleAreLoaded()
    {
        _repo.SaveCachedDocument(CreateDoc() with { IsInvoice = false, MatchedRule = "Werbung" });

        var result = Assert.Single(_repo.GetAllCachedResults());

        Assert.False(result.IsInvoice);
        Assert.False(result.ClassifiedManually);
        Assert.Equal("Werbung", result.MatchedRule);
        Assert.Equal("Invoice text content", _repo.GetDocumentText(1, "INBOX", 1, "invoice.pdf"));
    }

    [Fact]
    public void WhenUpdateClassificationCalledThenIsInvoiceIsUpdated()
    {
        _repo.SaveCachedDocument(CreateDoc() with { IsInvoice = false });

        _repo.UpdateClassification(1, "INBOX", 1, "invoice.pdf", true, 12m, "2026-01-01", "Neu GmbH", "Telekom", null);
        var result = Assert.Single(_repo.GetAllCachedResults());

        Assert.True(result.IsInvoice);
        Assert.Equal("Telekom", result.MatchedRule);

        _repo.UpdateClassification(1, "INBOX", 1, "invoice.pdf", false, null, null, null, "Werbung", null);
        Assert.False(_repo.GetAllCachedResults()[0].IsInvoice);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WhenSetClassifiedManuallyCalledThenIsInvoiceAndFlagAreSet(bool isInvoice)
    {
        _repo.SaveCachedDocument(CreateDoc() with { IsInvoice = !isInvoice });

        _repo.SetClassifiedManually(1, "INBOX", 1, "invoice.pdf", isInvoice);
        var result = Assert.Single(_repo.GetAllCachedResults());

        Assert.Equal(isInvoice, result.IsInvoice);
        Assert.True(result.ClassifiedManually);
    }

    [Fact]
    public void WhenManuallyClassifiedDocumentIsSavedAgainThenManualDecisionIsKept()
    {
        _repo.SaveCachedDocument(CreateDoc() with { IsInvoice = false });
        _repo.SetClassifiedManually(1, "INBOX", 1, "invoice.pdf", isInvoice: true);

        _repo.SaveCachedDocument(CreateDoc() with { IsInvoice = false, InvoiceIssuer = "Neu" });
        var result = Assert.Single(_repo.GetAllCachedResults());

        Assert.True(result.IsInvoice);
        Assert.True(result.ClassifiedManually);
        Assert.Equal("Neu", result.InvoiceIssuer);
    }

    [Fact]
    public void WhenRepositoryIsCreatedTwiceThenMigrationIsIdempotent()
    {
        using var second = new DocumentCacheRepository(_connection);

        second.SaveCachedDocument(CreateDoc() with { MatchedRule = "Regel" });

        Assert.Equal("Regel", _repo.GetAllCachedResults()[0].MatchedRule);
    }

    [Fact]
    public void WhenSameUidExistsInTwoFoldersThenBothAreKept()
    {
        _repo.SaveCachedDocument(CreateDoc() with { Folder = "INBOX", DocumentText = "inbox" });
        _repo.SaveCachedDocument(CreateDoc() with { Folder = "Archiv", DocumentText = "archiv" });

        var results = _repo.GetAllCachedResults();

        Assert.Equal(2, results.Count);
        Assert.Contains(results, r => r.Folder == "Archiv");
        Assert.Equal("inbox", _repo.GetDocumentText(1, "INBOX", 1, "invoice.pdf"));
        Assert.Equal("archiv", _repo.GetDocumentText(1, "Archiv", 1, "invoice.pdf"));
    }

    [Fact]
    public void WhenDocumentIsChangedInOneFolderThenOtherFolderStaysUntouched()
    {
        _repo.SaveCachedDocument(CreateDoc() with { Folder = "INBOX" });
        _repo.SaveCachedDocument(CreateDoc() with { Folder = "Archiv" });

        _repo.SetExcluded(1, "Archiv", 1, "invoice.pdf", true);

        Assert.False(_repo.GetAllCachedResults().Single(r => r.Folder == "INBOX").IsExcluded);
        Assert.True(_repo.GetAllCachedResults().Single(r => r.Folder == "Archiv").IsExcluded);
    }

    [Fact]
    public void WhenCacheIsInvalidatedForOneFolderThenOtherFoldersAreKept()
    {
        _repo.SaveCachedDocument(CreateDoc() with { Folder = "INBOX" });
        _repo.SaveCachedDocument(CreateDoc() with { Folder = "Archiv" });

        _repo.InvalidateCache(1, "Archiv");

        Assert.Equal("INBOX", Assert.Single(_repo.GetAllCachedResults()).Folder);
    }

    [Fact]
    public void WhenTableHasKeyWithoutFolderThenRowsMoveToInboxAndSameUidInOtherFolderIsPossible()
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
                VALUES (1, 'Test', 'test@example.com', 'imap.example.com', 'user', X'01');
                CREATE TABLE CachedDocuments (
                    AccountId INTEGER NOT NULL,
                    Uid INTEGER NOT NULL,
                    AttachmentName TEXT NOT NULL,
                    DocumentText TEXT NOT NULL,
                    AttachmentData BLOB NOT NULL DEFAULT X'',
                    "From" TEXT NOT NULL DEFAULT '',
                    ReceivedDate TEXT NOT NULL DEFAULT '',
                    Subject TEXT NOT NULL DEFAULT '',
                    InvoiceAmount REAL,
                    InvoiceDate TEXT,
                    InvoiceIssuer TEXT,
                    IsExcluded INTEGER NOT NULL DEFAULT 0,
                    ExportedDate TEXT,
                    MatchedRule TEXT,
                    IsInvoice INTEGER NOT NULL DEFAULT 1,
                    ClassifiedManually INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (AccountId, Uid, AttachmentName)
                );
                INSERT INTO CachedDocuments
                    (AccountId, Uid, AttachmentName, DocumentText, AttachmentData, InvoiceIssuer, IsExcluded, ClassifiedManually, IsInvoice)
                VALUES (1, 7, 'alt.pdf', 'Alter Text', X'0102', 'Alt GmbH', 1, 1, 0);
                """;
            cmd.ExecuteNonQuery();
        }

        using var repo = new DocumentCacheRepository(connection);
        var migrated = Assert.Single(repo.GetAllCachedResults());

        Assert.Equal("INBOX", migrated.Folder);
        Assert.Equal("Alt GmbH", migrated.InvoiceIssuer);
        Assert.True(migrated.IsExcluded);
        Assert.True(migrated.ClassifiedManually);
        Assert.False(migrated.IsInvoice);
        Assert.Null(migrated.InvoiceNumber);
        Assert.Equal([0x01, 0x02], repo.GetAttachmentData(1, "INBOX", 7, "alt.pdf"));

        repo.SaveCachedDocument(CreateDoc(uid: 7, attachmentName: "alt.pdf") with { Folder = "Archiv" });
        Assert.Equal(2, repo.GetAllCachedResults().Count);

        using var again = new DocumentCacheRepository(connection);
        Assert.Equal(2, again.GetAllCachedResults().Count);
    }

    [Fact]
    public void WhenDocumentSavedWithInvoiceNumberThenNumberIsReturnedAndUpdatedOnUpsert()
    {
        _repo.SaveCachedDocument(CreateDoc() with { InvoiceNumber = "RE-1" });
        Assert.Equal("RE-1", Assert.Single(_repo.GetAllCachedResults()).InvoiceNumber);

        _repo.SaveCachedDocument(CreateDoc() with { InvoiceNumber = "RE-2" });
        Assert.Equal("RE-2", Assert.Single(_repo.GetAllCachedResults()).InvoiceNumber);
    }

    [Fact]
    public void WhenTableLacksInvoiceNumberThenColumnIsAddedAndAllDataIsKept()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var cmd = connection.CreateCommand())
        {
            // Schema of version 1.2.0, before the invoice number was stored.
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
                VALUES (1, 'Test', 'test@example.com', 'imap.example.com', 'user', X'01');
                CREATE TABLE CachedDocuments (
                    AccountId INTEGER NOT NULL,
                    Folder TEXT NOT NULL DEFAULT 'INBOX',
                    Uid INTEGER NOT NULL,
                    AttachmentName TEXT NOT NULL,
                    DocumentText TEXT NOT NULL,
                    AttachmentData BLOB NOT NULL DEFAULT X'',
                    "From" TEXT NOT NULL DEFAULT '',
                    ReceivedDate TEXT NOT NULL DEFAULT '',
                    Subject TEXT NOT NULL DEFAULT '',
                    InvoiceAmount REAL,
                    InvoiceDate TEXT,
                    InvoiceIssuer TEXT,
                    IsExcluded INTEGER NOT NULL DEFAULT 0,
                    ExportedDate TEXT,
                    MatchedRule TEXT,
                    IsInvoice INTEGER NOT NULL DEFAULT 1,
                    ClassifiedManually INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (AccountId, Folder, Uid, AttachmentName),
                    FOREIGN KEY (AccountId) REFERENCES EmailAccounts(Id) ON DELETE CASCADE
                );
                INSERT INTO CachedDocuments
                    (AccountId, Folder, Uid, AttachmentName, DocumentText, AttachmentData, "From", ReceivedDate, Subject,
                     InvoiceAmount, InvoiceDate, InvoiceIssuer, IsExcluded, ExportedDate, MatchedRule, IsInvoice, ClassifiedManually)
                VALUES (1, 'Archiv', 7, 'alt.pdf', 'Alter Text', X'0102', 'a@example.com', '2025-03-01T10:00:00.0000000Z',
                        'Rechnung', 42.5, '2025-02-28', 'Alt GmbH', 1, '2025-03-02T09:00:00.0000000Z', 'Regel', 0, 1);
                """;
            cmd.ExecuteNonQuery();
        }

        using var repo = new DocumentCacheRepository(connection);
        var migrated = Assert.Single(repo.GetAllCachedResults());

        Assert.Null(migrated.InvoiceNumber);
        Assert.Equal("Archiv", migrated.Folder);
        Assert.Equal(7u, migrated.Uid);
        Assert.Equal("a@example.com", migrated.From);
        Assert.Equal("Rechnung", migrated.Subject);
        Assert.Equal(42.5m, migrated.InvoiceAmount);
        Assert.Equal("2025-02-28", migrated.InvoiceDate);
        Assert.Equal("Alt GmbH", migrated.InvoiceIssuer);
        Assert.True(migrated.IsExcluded);
        Assert.NotNull(migrated.ExportedDate);
        Assert.Equal("Regel", migrated.MatchedRule);
        Assert.False(migrated.IsInvoice);
        Assert.True(migrated.ClassifiedManually);
        Assert.Equal("Alter Text", repo.GetDocumentText(1, "Archiv", 7, "alt.pdf"));
        Assert.Equal([0x01, 0x02], repo.GetAttachmentData(1, "Archiv", 7, "alt.pdf"));

        repo.SaveCachedDocument(CreateDoc() with { InvoiceNumber = "RE-9" });
        using var again = new DocumentCacheRepository(connection);
        Assert.Contains(again.GetAllCachedResults(), r => r.InvoiceNumber == "RE-9");
    }

    [Fact]
    public void WhenDocumentIsClassifiedManuallyThenInvoiceNumberIsKept()
    {
        _repo.SaveCachedDocument(CreateDoc() with { InvoiceNumber = "RE-1" });

        _repo.SetClassifiedManually(1, "INBOX", 1, "invoice.pdf", isInvoice: false);

        Assert.Equal("RE-1", Assert.Single(_repo.GetAllCachedResults()).InvoiceNumber);
    }

    [Fact]
    public void WhenManuallyClassifiedDocumentIsReclassifiedThenInvoiceNumberIsKept()
    {
        _repo.SaveCachedDocument(CreateDoc() with { InvoiceNumber = "RE-1" });
        _repo.SetClassifiedManually(1, "INBOX", 1, "invoice.pdf", isInvoice: true);

        Assert.False(_repo.UpdateClassification(1, "INBOX", 1, "invoice.pdf", true, 1m, null, null, null, "RE-2"));

        Assert.Equal("RE-1", Assert.Single(_repo.GetAllCachedResults()).InvoiceNumber);
    }

    [Fact]
    public void WhenDocumentsAreMovedThenInvoiceNumberIsKept()
    {
        _repo.SaveCachedDocument(CreateDoc() with { InvoiceNumber = "RE-1" });

        Assert.Equal(1, _repo.MoveDocuments(1, "INBOX", 1, "Archiv", 5));

        var moved = Assert.Single(_repo.GetAllCachedResults());
        Assert.Equal("Archiv", moved.Folder);
        Assert.Equal("RE-1", moved.InvoiceNumber);
    }
}
