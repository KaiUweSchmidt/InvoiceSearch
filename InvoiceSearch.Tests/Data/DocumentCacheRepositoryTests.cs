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
    public void WhenDocumentTextIsUpdatedThenNewTextIsReturnedAndClassificationKept()
    {
        _repo.SaveCachedDocument(CreateDoc());

        _repo.UpdateDocumentText(1, "INBOX", 1, "invoice.pdf", "Neuer Text");

        Assert.Equal("Neuer Text", _repo.GetDocumentText(1, "INBOX", 1, "invoice.pdf"));
        Assert.Equal(CreateDoc().InvoiceAmount, Assert.Single(_repo.GetAllCachedResults()).InvoiceAmount);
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
    public void WhenUncertainAmountIsSavedThenItIsLoadedAsUncertain()
    {
        _repo.SaveCachedDocument(CreateDoc() with { IsAmountUncertain = true });

        Assert.True(Assert.Single(_repo.GetAllCachedResults()).IsAmountUncertain);
    }

    [Fact]
    public void WhenDocumentIsSavedAgainWithCertainAmountThenMarkIsRemoved()
    {
        _repo.SaveCachedDocument(CreateDoc() with { IsAmountUncertain = true });
        _repo.SaveCachedDocument(CreateDoc());

        Assert.False(Assert.Single(_repo.GetAllCachedResults()).IsAmountUncertain);
    }

    [Fact]
    public void WhenReclassificationMarksOrClearsUncertainAmountThenMarkIsStored()
    {
        _repo.SaveCachedDocument(CreateDoc());

        _repo.UpdateClassification(1, "INBOX", 1, "invoice.pdf", true, 500m, null, null, null, null, amountUncertain: true);
        Assert.True(Assert.Single(_repo.GetAllCachedResults()).IsAmountUncertain);

        _repo.UpdateClassification(1, "INBOX", 1, "invoice.pdf", true, 500m, null, null, null, null);
        Assert.False(Assert.Single(_repo.GetAllCachedResults()).IsAmountUncertain);
    }

    [Fact]
    public void WhenUncertainIssuerAndNumberAreSavedThenTheyAreLoadedAsUncertain()
    {
        _repo.SaveCachedDocument(CreateDoc() with { IsIssuerUncertain = true, IsInvoiceNumberUncertain = true });

        var result = Assert.Single(_repo.GetAllCachedResults());
        Assert.True(result.IsIssuerUncertain);
        Assert.True(result.IsInvoiceNumberUncertain);
        Assert.False(result.IsAmountUncertain);
    }

    [Fact]
    public void WhenDocumentIsSavedAgainWithCertainIssuerAndNumberThenMarksAreRemoved()
    {
        _repo.SaveCachedDocument(CreateDoc() with { IsIssuerUncertain = true, IsInvoiceNumberUncertain = true });
        _repo.SaveCachedDocument(CreateDoc());

        var result = Assert.Single(_repo.GetAllCachedResults());
        Assert.False(result.IsIssuerUncertain);
        Assert.False(result.IsInvoiceNumberUncertain);
    }

    [Fact]
    public void WhenReclassificationMarksOrClearsUncertainIssuerAndNumberThenMarksAreStored()
    {
        _repo.SaveCachedDocument(CreateDoc());

        _repo.UpdateClassification(1, "INBOX", 1, "invoice.pdf", true, 500m, null, "Erfunden AG", null, "X-1",
            issuerUncertain: true, invoiceNumberUncertain: true);
        var marked = Assert.Single(_repo.GetAllCachedResults());
        Assert.True(marked.IsIssuerUncertain);
        Assert.True(marked.IsInvoiceNumberUncertain);

        _repo.UpdateClassification(1, "INBOX", 1, "invoice.pdf", true, 500m, null, "Erfunden AG", null, "X-1");
        var cleared = Assert.Single(_repo.GetAllCachedResults());
        Assert.False(cleared.IsIssuerUncertain);
        Assert.False(cleared.IsInvoiceNumberUncertain);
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
        // Different content, otherwise the exclusion would apply to both copies.
        _repo.SaveCachedDocument(CreateDoc() with { Folder = "Archiv", AttachmentData = [0x01] });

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

    private void AddSecondAccount()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO EmailAccounts (Id, DisplayName, EmailAddress, ImapServer, Username, EncryptedPassword)
            VALUES (2, 'Zweites', 'zwei@example.com', 'imap.example.com', 'user2', X'01')
            """;
        cmd.ExecuteNonQuery();
    }

    private CachedDocument SaveCopyInSecondAccount(DateTime? receivedDate = null)
    {
        AddSecondAccount();
        var copy = CreateDoc(uid: 50, attachmentName: "kopie.pdf") with
        {
            AccountId = 2,
            ReceivedDate = receivedDate ?? new DateTime(2024, 6, 16, 10, 0, 0, DateTimeKind.Utc)
        };
        _repo.SaveCachedDocument(copy);
        return copy;
    }

    [Fact]
    public void WhenSameContentIsInTwoAccountsThenLaterReceivedCopyIsDuplicate()
    {
        _repo.SaveCachedDocument(CreateDoc());
        SaveCopyInSecondAccount();
        _repo.SaveCachedDocument(CreateDoc(uid: 2) with { AttachmentData = [0x01] });

        var results = _repo.GetAllCachedResults();

        var original = results.Single(r => r.AccountId == 1 && r.Uid == 1);
        var copy = results.Single(r => r.AccountId == 2);
        var other = results.Single(r => r.Uid == 2);
        Assert.Equal(CachedDocument.ComputeContentHash([0xFF, 0xD8]), original.ContentHash);
        Assert.Equal(original.ContentHash, copy.ContentHash);
        Assert.Equal(2, original.CopyCount);
        Assert.False(original.IsDuplicate);
        Assert.True(copy.IsDuplicate);
        Assert.Equal(1, other.CopyCount);
        Assert.False(other.IsDuplicate);
        Assert.Equal(string.Empty, other.CopiesText);
    }

    [Fact]
    public void WhenDocumentsHaveNoContentThenTheyAreNoDuplicates()
    {
        _repo.SaveCachedDocument(CreateDoc(uid: 1) with { AttachmentData = [] });
        _repo.SaveCachedDocument(CreateDoc(uid: 2) with { AttachmentData = [] });
        _repo.SetExcluded(1, "INBOX", 1, "invoice.pdf", true);

        var results = _repo.GetAllCachedResults();

        Assert.All(results, r => Assert.Null(r.ContentHash));
        Assert.All(results, r => Assert.Equal(1, r.CopyCount));
        Assert.False(results.Single(r => r.Uid == 2).IsExcluded);
    }

    [Fact]
    public void WhenCopyIsExcludedThenAllCopiesAreExcludedAndIncludedAgain()
    {
        _repo.SaveCachedDocument(CreateDoc());
        SaveCopyInSecondAccount();

        _repo.SetExcluded(2, "INBOX", 50, "kopie.pdf", true);
        Assert.All(_repo.GetAllCachedResults(), r => Assert.True(r.IsExcluded));

        _repo.SetExcluded(1, "INBOX", 1, "invoice.pdf", false);
        Assert.All(_repo.GetAllCachedResults(), r => Assert.False(r.IsExcluded));
    }

    [Fact]
    public void WhenCopyIsClassifiedManuallyThenAllCopiesAreClassifiedManually()
    {
        _repo.SaveCachedDocument(CreateDoc());
        SaveCopyInSecondAccount();

        _repo.SetClassifiedManually(1, "INBOX", 1, "invoice.pdf", isInvoice: false);

        Assert.All(_repo.GetAllCachedResults(), r =>
        {
            Assert.False(r.IsInvoice);
            Assert.True(r.ClassifiedManually);
        });
    }

    [Fact]
    public void WhenCopyIsExportedThenOpenCopiesGetTheDateAndEarlierExportsKeepTheirs()
    {
        _repo.SaveCachedDocument(CreateDoc());
        SaveCopyInSecondAccount();
        _repo.SaveCachedDocument(CreateDoc(uid: 3) with { ExportedDate = new DateTime(2024, 1, 1, 0, 0, 0) });
        var exportTime = new DateTime(2024, 7, 1, 12, 0, 0);

        _repo.SetExportedDate(1, "INBOX", 1, "invoice.pdf", exportTime);

        var results = _repo.GetAllCachedResults();
        Assert.Equal(exportTime, results.Single(r => r.AccountId == 2).ExportedDate);
        Assert.Equal(new DateTime(2024, 1, 1, 0, 0, 0), results.Single(r => r.Uid == 3).ExportedDate);
    }

    [Fact]
    public void WhenNewCopyOfDecidedContentIsSavedThenItTakesOverTheDecisions()
    {
        var exportTime = new DateTime(2024, 7, 1, 12, 0, 0);
        _repo.SaveCachedDocument(CreateDoc());
        _repo.SetExcluded(1, "INBOX", 1, "invoice.pdf", true);
        _repo.SetClassifiedManually(1, "INBOX", 1, "invoice.pdf", isInvoice: false);
        _repo.SetExportedDate(1, "INBOX", 1, "invoice.pdf", exportTime);

        SaveCopyInSecondAccount();

        var copy = _repo.GetAllCachedResults().Single(r => r.AccountId == 2);
        Assert.True(copy.IsExcluded);
        Assert.False(copy.IsInvoice);
        Assert.True(copy.ClassifiedManually);
        Assert.Equal(exportTime, copy.ExportedDate);
    }

    [Fact]
    public void WhenTableLacksContentHashThenHashesAreFilledInAndAllDataIsKept()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var cmd = connection.CreateCommand())
        {
            // Schema with invoice number, before duplicates across accounts were recognized.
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
                VALUES (1, 'A', 'a@example.com', 'imap.example.com', 'a', X'01'),
                       (2, 'B', 'b@example.com', 'imap.example.com', 'b', X'01');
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
                    InvoiceNumber TEXT,
                    PRIMARY KEY (AccountId, Folder, Uid, AttachmentName),
                    FOREIGN KEY (AccountId) REFERENCES EmailAccounts(Id) ON DELETE CASCADE
                );
                INSERT INTO CachedDocuments
                    (AccountId, Folder, Uid, AttachmentName, DocumentText, AttachmentData, "From", ReceivedDate, Subject,
                     InvoiceAmount, InvoiceDate, InvoiceIssuer, IsExcluded, ExportedDate, MatchedRule, IsInvoice, ClassifiedManually,
                     InvoiceNumber)
                VALUES (1, 'INBOX', 7, 'a.pdf', 'Text A', X'0102', 'x@example.com', '2025-03-01T10:00:00.0000000Z',
                        'Rechnung', 42.5, '2025-02-28', 'Alt GmbH', 0, '2025-03-02T09:00:00.0000000Z', 'Regel', 1, 1, 'RE-7'),
                       (2, 'Archiv', 9, 'b.pdf', 'Text B', X'0102', 'x@example.com', '2025-03-03T10:00:00.0000000Z',
                        'Rechnung', 42.5, '2025-02-28', 'Alt GmbH', 1, NULL, NULL, 1, 0, 'RE-7'),
                       (2, 'INBOX', 10, 'leer.pdf', 'Ohne Inhalt', X'', '', '2025-03-04T10:00:00.0000000Z',
                        '', NULL, NULL, NULL, 0, NULL, NULL, 1, 0, NULL);
                """;
            cmd.ExecuteNonQuery();
        }

        using var repo = new DocumentCacheRepository(connection);
        var results = repo.GetAllCachedResults();

        Assert.Equal(3, results.Count);
        var a = results.Single(r => r.AccountId == 1);
        var b = results.Single(r => r.Uid == 9);
        var empty = results.Single(r => r.Uid == 10);
        Assert.Equal(CachedDocument.ComputeContentHash([0x01, 0x02]), a.ContentHash);
        Assert.Equal(a.ContentHash, b.ContentHash);
        Assert.Null(empty.ContentHash);
        Assert.False(a.IsDuplicate);
        Assert.True(b.IsDuplicate);

        // Decisions of older versions stay as they were; they are not merged by the migration.
        Assert.False(a.IsExcluded);
        Assert.NotNull(a.ExportedDate);
        Assert.True(a.ClassifiedManually);
        Assert.Equal("RE-7", a.InvoiceNumber);
        Assert.Equal(42.5m, a.InvoiceAmount);
        Assert.False(a.IsAmountUncertain);
        Assert.Equal("Alt GmbH", a.InvoiceIssuer);
        Assert.False(a.IsIssuerUncertain);
        Assert.False(a.IsInvoiceNumberUncertain);
        Assert.Equal("Regel", a.MatchedRule);
        Assert.True(b.IsExcluded);
        Assert.Null(b.ExportedDate);
        Assert.Equal("Archiv", b.Folder);
        Assert.Equal([0x01, 0x02], repo.GetAttachmentData(2, "Archiv", 9, "b.pdf"));
        Assert.Equal("Ohne Inhalt", repo.GetDocumentText(2, "INBOX", 10, "leer.pdf"));

        using var again = new DocumentCacheRepository(connection);
        Assert.Equal(results, again.GetAllCachedResults());
    }

    [Fact]
    public void WhenTableHasKeyWithoutFolderThenContentHashIsFilledInAfterRebuild()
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
                VALUES (1, 'A', 'a@example.com', 'imap.example.com', 'a', X'01');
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
                INSERT INTO CachedDocuments (AccountId, Uid, AttachmentName, DocumentText, AttachmentData)
                VALUES (1, 7, 'alt.pdf', 'Alter Text', X'0102');
                """;
            cmd.ExecuteNonQuery();
        }

        using var repo = new DocumentCacheRepository(connection);

        Assert.Equal(CachedDocument.ComputeContentHash([0x01, 0x02]), Assert.Single(repo.GetAllCachedResults()).ContentHash);
    }

    [Fact]
    public void WhenTableLacksEmbeddingColumnsThenTheyAreAddedAndRowsAreKept()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                CREATE TABLE EmailAccounts (Id INTEGER PRIMARY KEY AUTOINCREMENT, DisplayName TEXT NOT NULL);
                INSERT INTO EmailAccounts (Id, DisplayName) VALUES (1, 'Test');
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
                    InvoiceNumber TEXT,
                    ContentHash TEXT,
                    AmountUncertain INTEGER NOT NULL DEFAULT 0,
                    IssuerUncertain INTEGER NOT NULL DEFAULT 0,
                    InvoiceNumberUncertain INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (AccountId, Folder, Uid, AttachmentName)
                );
                INSERT INTO CachedDocuments (AccountId, Uid, AttachmentName, DocumentText, IsInvoice, ClassifiedManually)
                VALUES (1, 7, 'lohn.pdf', 'Gehaltsnachweis', 0, 1);
                """;
            cmd.ExecuteNonQuery();
        }

        using var repo = new DocumentCacheRepository(connection);

        var decision = Assert.Single(repo.GetManualDecisions());
        Assert.Equal("Gehaltsnachweis", decision.DocumentText);
        Assert.False(decision.IsInvoice);
        Assert.Null(decision.Embedding);

        repo.UpdateEmbedding(1, "INBOX", 7, "lohn.pdf", new DocumentEmbedding("bge-m3", [0.5f, -1f]));
        var stored = repo.GetEmbedding(1, "INBOX", 7, "lohn.pdf");
        Assert.Equal("bge-m3", stored!.Model);
        Assert.Equal([0.5f, -1f], stored.Vector);
    }

    [Fact]
    public void WhenDocumentWithEmbeddingIsSavedThenEmbeddingAndModelAreStored()
    {
        _repo.SaveCachedDocument(CreateDoc() with { Embedding = [1f, 2f, 3f], EmbeddingModel = "bge-m3" });

        var stored = _repo.GetEmbedding(1, "INBOX", 1, "invoice.pdf");

        Assert.Equal("bge-m3", stored!.Model);
        Assert.Equal([1f, 2f, 3f], stored.Vector);
    }

    [Fact]
    public void WhenDocumentWithoutEmbeddingIsSavedThenGetEmbeddingReturnsNull()
    {
        _repo.SaveCachedDocument(CreateDoc());

        Assert.Null(_repo.GetEmbedding(1, "INBOX", 1, "invoice.pdf"));
    }

    [Fact]
    public void WhenDocumentsAreClassifiedThenOnlyManualOnesWithTextAreManualDecisions()
    {
        _repo.SaveCachedDocument(CreateDoc(1));
        _repo.SaveCachedDocument(CreateDoc(2) with { ClassifiedManually = true, IsInvoice = false });
        _repo.SaveCachedDocument(CreateDoc(3) with { ClassifiedManually = true, IsInvoice = false, DocumentText = " " });

        Assert.Equal(2u, Assert.Single(_repo.GetManualDecisions()).Uid);
    }
}
