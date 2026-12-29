using System.Runtime.InteropServices;
using InvoiceSearch.Models;
using Microsoft.Data.Sqlite;

namespace InvoiceSearch.Data;

/// <summary>
/// Provides cached document storage in SQLite with schema migration support.
/// </summary>
public sealed class DocumentCacheRepository : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly bool _ownsConnection;

    public DocumentCacheRepository()
    {
        _connection = SqliteDatabase.OpenDefault();
        _ownsConnection = true;
        EnsureSchema();
    }

    /// <summary>
    /// Creates a repository using an existing open connection (for testing).
    /// </summary>
    public DocumentCacheRepository(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        _connection = connection;
        _ownsConnection = false;
        EnsureSchema();
    }

    private const string CreateTableColumns = """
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
                Embedding BLOB,
                EmbeddingModel TEXT,
                PRIMARY KEY (AccountId, Folder, Uid, AttachmentName),
                FOREIGN KEY (AccountId) REFERENCES EmailAccounts(Id) ON DELETE CASCADE
            """;

    private void EnsureSchema()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"CREATE TABLE IF NOT EXISTS CachedDocuments ({CreateTableColumns})";
        cmd.ExecuteNonQuery();

        EnsureColumn("CachedDocuments", "MatchedRule", "TEXT");
        // Older versions cached invoices only, so existing rows are invoices.
        EnsureColumn("CachedDocuments", "IsInvoice", "INTEGER NOT NULL DEFAULT 1");
        EnsureColumn("CachedDocuments", "ClassifiedManually", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("CachedDocuments", "InvoiceNumber", "TEXT");
        EnsureColumn("CachedDocuments", "ContentHash", "TEXT");
        EnsureColumn("CachedDocuments", "AmountUncertain", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("CachedDocuments", "IssuerUncertain", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("CachedDocuments", "InvoiceNumberUncertain", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn("CachedDocuments", "Embedding", "BLOB");
        EnsureColumn("CachedDocuments", "EmbeddingModel", "TEXT");
        MigrateFolderIntoKey();
        BackfillContentHashes();

        // Created after the rebuild above, which would drop it together with the old table.
        cmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_CachedDocuments_ContentHash ON CachedDocuments (ContentHash)";
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Rows cached by older versions have no content hash yet. Only rows with content are touched, so this
    /// finds nothing to do after the first run.
    /// </summary>
    private void BackfillContentHashes()
    {
        var pending = new List<(long RowId, string Hash)>();
        using (var select = _connection.CreateCommand())
        {
            select.CommandText = "SELECT rowid, AttachmentData FROM CachedDocuments WHERE ContentHash IS NULL AND length(AttachmentData) > 0";
            using var reader = select.ExecuteReader();
            while (reader.Read())
                pending.Add((reader.GetInt64(0), CachedDocument.ComputeContentHash((byte[])reader.GetValue(1))!));
        }

        if (pending.Count == 0)
            return;

        using var transaction = _connection.BeginTransaction();
        using var update = _connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE CachedDocuments SET ContentHash = @hash WHERE rowid = @rowId";
        var hash = update.Parameters.Add("@hash", SqliteType.Text);
        var rowId = update.Parameters.Add("@rowId", SqliteType.Integer);
        foreach (var row in pending)
        {
            hash.Value = row.Hash;
            rowId.Value = row.RowId;
            update.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>
    /// A UID is only unique within a folder, so the folder becomes part of the primary key. SQLite cannot
    /// change a primary key, so the table is rebuilt; existing rows belong to the INBOX, the only folder
    /// older versions searched.
    /// </summary>
    private void MigrateFolderIntoKey()
    {
        using (var check = _connection.CreateCommand())
        {
            check.CommandText = "SELECT COUNT(*) FROM pragma_table_info('CachedDocuments') WHERE name = 'Folder'";
            if ((long)check.ExecuteScalar()! > 0)
                return;
        }

        // Rows of accounts deleted before foreign keys were enforced must survive the copy, and the pragma
        // has no effect inside a transaction.
        var foreignKeys = SetForeignKeys(false);
        try
        {
            RebuildWithFolderKey();
        }
        finally
        {
            SetForeignKeys(foreignKeys);
        }
    }

    private bool SetForeignKeys(bool enabled)
    {
        using var pragma = _connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys";
        var previous = (long)pragma.ExecuteScalar()! != 0;
        pragma.CommandText = $"PRAGMA foreign_keys = {(enabled ? "ON" : "OFF")}";
        pragma.ExecuteNonQuery();
        return previous;
    }

    private void RebuildWithFolderKey()
    {
        using var transaction = _connection.BeginTransaction();
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = $"""
            ALTER TABLE CachedDocuments RENAME TO CachedDocuments_old;
            CREATE TABLE CachedDocuments ({CreateTableColumns});
            INSERT INTO CachedDocuments
                (AccountId, Folder, Uid, AttachmentName, DocumentText, AttachmentData, "From", ReceivedDate, Subject,
                 InvoiceAmount, InvoiceDate, InvoiceIssuer, IsExcluded, ExportedDate, MatchedRule, IsInvoice, ClassifiedManually,
                 InvoiceNumber)
            SELECT AccountId, '{EmailAccount.DefaultFolder}', Uid, AttachmentName, DocumentText, AttachmentData, "From", ReceivedDate, Subject,
                   InvoiceAmount, InvoiceDate, InvoiceIssuer, IsExcluded, ExportedDate, MatchedRule, IsInvoice, ClassifiedManually,
                   InvoiceNumber
            FROM CachedDocuments_old;
            DROP TABLE CachedDocuments_old;
            """;
        cmd.ExecuteNonQuery();
        transaction.Commit();
    }

    private void EnsureColumn(string table, string column, string definition)
        => SqliteDatabase.EnsureColumn(_connection, table, column, definition);

    /// <summary>
    /// Saves or updates a cached document with all data. A manual invoice/non-invoice decision
    /// of an existing row is kept. A new copy of content that is already cached, e.g. the same invoice
    /// received in another account, takes over the exclusion, the manual classification and the export
    /// date of the existing copies.
    /// </summary>
    public void SaveCachedDocument(CachedDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);

        var contentHash = CachedDocument.ComputeContentHash(doc.AttachmentData);
        var copies = contentHash is null ? null : GetCopyDecisions(contentHash);
        var isExcluded = doc.IsExcluded || copies?.IsExcluded == true;
        var exportedDate = doc.ExportedDate ?? copies?.ExportedDate;
        var classifiedManually = doc.ClassifiedManually || copies?.ManualIsInvoice is not null;
        var isInvoice = doc.ClassifiedManually ? doc.IsInvoice : copies?.ManualIsInvoice ?? doc.IsInvoice;

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO CachedDocuments
                (AccountId, Folder, Uid, AttachmentName, DocumentText, AttachmentData,
                 "From", ReceivedDate, Subject, InvoiceAmount, InvoiceDate, InvoiceIssuer, IsExcluded, ExportedDate, MatchedRule,
                 IsInvoice, ClassifiedManually, InvoiceNumber, ContentHash, AmountUncertain, IssuerUncertain,
                 InvoiceNumberUncertain, Embedding, EmbeddingModel)
            VALUES
                (@accountId, @folder, @uid, @attachmentName, @documentText, @attachmentData,
                 @from, @receivedDate, @subject, @amount, @invoiceDate, @issuer, @isExcluded, @exportedDate, @matchedRule,
                 @isInvoice, @classifiedManually, @invoiceNumber, @contentHash, @amountUncertain, @issuerUncertain,
                 @invoiceNumberUncertain, @embedding, @embeddingModel)
            ON CONFLICT(AccountId, Folder, Uid, AttachmentName) DO UPDATE SET
                DocumentText = @documentText,
                Embedding = @embedding,
                EmbeddingModel = @embeddingModel,
                AttachmentData = @attachmentData,
                ContentHash = @contentHash,
                InvoiceAmount = @amount,
                AmountUncertain = @amountUncertain,
                InvoiceDate = @invoiceDate,
                InvoiceIssuer = @issuer,
                IssuerUncertain = @issuerUncertain,
                InvoiceNumber = @invoiceNumber,
                InvoiceNumberUncertain = @invoiceNumberUncertain,
                MatchedRule = @matchedRule,
                IsInvoice = CASE WHEN ClassifiedManually = 1 THEN IsInvoice ELSE @isInvoice END
            """;
        cmd.Parameters.AddWithValue("@accountId", doc.AccountId);
        cmd.Parameters.AddWithValue("@folder", doc.Folder);
        cmd.Parameters.AddWithValue("@uid", (long)doc.Uid);
        cmd.Parameters.AddWithValue("@attachmentName", doc.AttachmentName);
        cmd.Parameters.AddWithValue("@documentText", doc.DocumentText);
        cmd.Parameters.AddWithValue("@attachmentData", doc.AttachmentData);
        cmd.Parameters.AddWithValue("@from", doc.From);
        cmd.Parameters.AddWithValue("@receivedDate", doc.ReceivedDate.ToString("o"));
        cmd.Parameters.AddWithValue("@subject", doc.Subject);
        cmd.Parameters.AddWithValue("@amount", doc.InvoiceAmount.HasValue ? doc.InvoiceAmount.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("@invoiceDate", doc.InvoiceDate ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@issuer", doc.InvoiceIssuer ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@isExcluded", isExcluded ? 1 : 0);
        cmd.Parameters.AddWithValue("@exportedDate", exportedDate.HasValue ? exportedDate.Value.ToString("o") : DBNull.Value);
        cmd.Parameters.AddWithValue("@matchedRule", doc.MatchedRule ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@isInvoice", isInvoice ? 1 : 0);
        cmd.Parameters.AddWithValue("@classifiedManually", classifiedManually ? 1 : 0);
        cmd.Parameters.AddWithValue("@invoiceNumber", doc.InvoiceNumber ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@contentHash", contentHash ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@amountUncertain", doc.IsAmountUncertain ? 1 : 0);
        cmd.Parameters.AddWithValue("@issuerUncertain", doc.IsIssuerUncertain ? 1 : 0);
        cmd.Parameters.AddWithValue("@invoiceNumberUncertain", doc.IsInvoiceNumberUncertain ? 1 : 0);
        AddEmbeddingParameters(cmd, doc.Embedding is null ? null : new DocumentEmbedding(doc.EmbeddingModel!, doc.Embedding));
        cmd.ExecuteNonQuery();
    }

    private static void AddEmbeddingParameters(SqliteCommand cmd, DocumentEmbedding? embedding)
    {
        cmd.Parameters.Add("@embedding", SqliteType.Blob).Value =
            embedding is null ? DBNull.Value : MemoryMarshal.AsBytes(embedding.Vector.AsSpan()).ToArray();
        cmd.Parameters.AddWithValue("@embeddingModel", embedding?.Model ?? (object)DBNull.Value);
    }

    private static float[] ReadVector(byte[] blob) => MemoryMarshal.Cast<byte, float>(blob).ToArray();

    /// <summary>
    /// Returns the stored embedding of a document, or <c>null</c> if it has none.
    /// </summary>
    public DocumentEmbedding? GetEmbedding(int accountId, string folder, uint uid, string attachmentName)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"SELECT EmbeddingModel, Embedding FROM CachedDocuments WHERE {KeyCondition} AND Embedding IS NOT NULL";
        AddKeyParameters(cmd, accountId, folder, uid, attachmentName);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? new DocumentEmbedding(reader.GetString(0), ReadVector((byte[])reader.GetValue(1))) : null;
    }

    /// <summary>
    /// Stores the embedding of a document's text, replacing one of another model.
    /// </summary>
    public void UpdateEmbedding(int accountId, string folder, uint uid, string attachmentName, DocumentEmbedding embedding)
    {
        ArgumentNullException.ThrowIfNull(embedding);

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"UPDATE CachedDocuments SET Embedding = @embedding, EmbeddingModel = @embeddingModel WHERE {KeyCondition}";
        AddKeyParameters(cmd, accountId, folder, uid, attachmentName);
        AddEmbeddingParameters(cmd, embedding);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Returns the stored embeddings of all documents computed by <paramref name="model"/>; others are not comparable.
    /// </summary>
    public List<StoredEmbedding> GetEmbeddings(string model)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT AccountId, Folder, Uid, AttachmentName, Embedding
            FROM CachedDocuments
            WHERE Embedding IS NOT NULL AND EmbeddingModel = @model
            """;
        cmd.Parameters.AddWithValue("@model", model);

        var embeddings = new List<StoredEmbedding>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            embeddings.Add(new StoredEmbedding(
                reader.GetInt32(0),
                reader.GetString(1),
                (uint)reader.GetInt64(2),
                reader.GetString(3),
                ReadVector((byte[])reader.GetValue(4))));
        }

        return embeddings;
    }

    /// <summary>Whether any document has an embedding of <paramref name="model"/>.</summary>
    public bool HasEmbeddings(string model)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT EXISTS (SELECT 1 FROM CachedDocuments WHERE Embedding IS NOT NULL AND EmbeddingModel = @model)";
        cmd.Parameters.AddWithValue("@model", model);
        return (long)cmd.ExecuteScalar()! != 0;
    }

    /// <summary>
    /// Returns the documents classified by hand that have a text, with their stored embedding if any: the decisions
    /// new documents are compared with.
    /// </summary>
    public List<ManualDecision> GetManualDecisions()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT AccountId, Folder, Uid, AttachmentName, IsInvoice, ContentHash, DocumentText, EmbeddingModel, Embedding
            FROM CachedDocuments
            WHERE ClassifiedManually = 1 AND trim(DocumentText) <> ''
            """;

        var decisions = new List<ManualDecision>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            decisions.Add(new ManualDecision(
                reader.GetInt32(0),
                reader.GetString(1),
                (uint)reader.GetInt64(2),
                reader.GetString(3),
                reader.GetInt32(4) != 0,
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetString(6),
                reader.IsDBNull(8) ? null : new DocumentEmbedding(reader.GetString(7), ReadVector((byte[])reader.GetValue(8)))));
        }

        return decisions;
    }

    private static void AddKeyParameters(SqliteCommand cmd, int accountId, string folder, uint uid, string attachmentName)
    {
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
    }

    private sealed record CopyDecisions(bool IsExcluded, DateTime? ExportedDate, bool? ManualIsInvoice);

    /// <summary>
    /// Returns the decisions already made for cached copies of the content, or <c>null</c> if there is none.
    /// Copies cached before duplicates were recognized may disagree: then exclusion wins, the earliest
    /// export date counts and any manual classification is taken.
    /// </summary>
    private CopyDecisions? GetCopyDecisions(string contentHash)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*), MAX(IsExcluded), MIN(ExportedDate),
                   (SELECT IsInvoice FROM CachedDocuments WHERE ContentHash = @hash AND ClassifiedManually = 1 LIMIT 1)
            FROM CachedDocuments WHERE ContentHash = @hash
            """;
        cmd.Parameters.AddWithValue("@hash", contentHash);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        if (reader.GetInt64(0) == 0)
            return null;

        return new CopyDecisions(
            reader.GetInt64(1) != 0,
            reader.IsDBNull(2) ? null : ParseDate(reader.GetString(2)),
            reader.IsDBNull(3) ? null : reader.GetInt64(3) != 0);
    }

    private static DateTime? ParseDate(string value) => DateTime.TryParse(value, out var date) ? date : null;

    /// <summary>
    /// Returns all cached documents (invoices and non-invoices) as display DTOs ordered by date descending.
    /// Of several copies of the same content, the earliest received one is the original and the others
    /// are duplicates.
    /// </summary>
    public List<InvoiceSearchResult> GetAllCachedResults()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT AccountId, Folder, Uid, "From", ReceivedDate, Subject, AttachmentName,
                   InvoiceAmount, InvoiceDate, InvoiceIssuer, IsExcluded, ExportedDate, MatchedRule,
                   IsInvoice, ClassifiedManually, InvoiceNumber, ContentHash, AmountUncertain,
                   IssuerUncertain, InvoiceNumberUncertain,
                   CASE WHEN ContentHash IS NULL THEN 1 ELSE COUNT(*) OVER (PARTITION BY ContentHash) END,
                   CASE WHEN ContentHash IS NULL THEN 1 ELSE ROW_NUMBER() OVER (
                       PARTITION BY ContentHash ORDER BY ReceivedDate, AccountId, Folder, Uid, AttachmentName) END
            FROM CachedDocuments
            ORDER BY ReceivedDate DESC
            """;

        var results = new List<InvoiceSearchResult>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new InvoiceSearchResult
            {
                AccountId = reader.GetInt32(0),
                Folder = reader.GetString(1),
                Uid = (uint)reader.GetInt64(2),
                From = reader.GetString(3),
                ReceivedDate = DateTime.TryParse(reader.GetString(4), out var dt) ? dt : DateTime.MinValue,
                Subject = reader.GetString(5),
                AttachmentName = reader.GetString(6),
                InvoiceAmount = reader.IsDBNull(7) ? null : reader.GetDecimal(7),
                InvoiceDate = reader.IsDBNull(8) ? null : reader.GetString(8),
                InvoiceIssuer = reader.IsDBNull(9) ? null : reader.GetString(9),
                IsExcluded = reader.GetInt32(10) != 0,
                ExportedDate = reader.IsDBNull(11) ? null : DateTime.TryParse(reader.GetString(11), out var ed) ? ed : null,
                MatchedRule = reader.IsDBNull(12) ? null : reader.GetString(12),
                IsInvoice = reader.GetInt32(13) != 0,
                ClassifiedManually = reader.GetInt32(14) != 0,
                InvoiceNumber = reader.IsDBNull(15) ? null : reader.GetString(15),
                ContentHash = reader.IsDBNull(16) ? null : reader.GetString(16),
                IsAmountUncertain = reader.GetInt32(17) != 0,
                IsIssuerUncertain = reader.GetInt32(18) != 0,
                IsInvoiceNumberUncertain = reader.GetInt32(19) != 0,
                CopyCount = reader.GetInt32(20),
                IsDuplicate = reader.GetInt64(21) > 1
            });
        }

        return results;
    }

    /// <summary>
    /// Returns the document text for offline reclassification.
    /// </summary>
    public string? GetDocumentText(int accountId, string folder, uint uid, string attachmentName)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT DocumentText FROM CachedDocuments
            WHERE AccountId = @accountId AND Folder = @folder AND Uid = @uid AND AttachmentName = @attachmentName
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>
    /// Replaces the document text, e.g. after extracting it again from the stored attachment.
    /// </summary>
    public void UpdateDocumentText(int accountId, string folder, uint uid, string attachmentName, string documentText)
    {
        ArgumentNullException.ThrowIfNull(documentText);

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"UPDATE CachedDocuments SET DocumentText = @documentText WHERE {KeyCondition}";
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
        cmd.Parameters.AddWithValue("@documentText", documentText);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Returns the cached attachment data for export or opening.
    /// </summary>
    public byte[]? GetAttachmentData(int accountId, string folder, uint uid, string attachmentName)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT AttachmentData FROM CachedDocuments
            WHERE AccountId = @accountId AND Folder = @folder AND Uid = @uid AND AttachmentName = @attachmentName
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
        return cmd.ExecuteScalar() as byte[];
    }

    /// <summary>
    /// Updates classification fields after reclassification. Returns <c>false</c> without changing anything if
    /// the document was classified by hand or deleted, possibly by another process since it was read.
    /// </summary>
    public bool UpdateClassification(int accountId, string folder, uint uid, string attachmentName,
        bool isInvoice, decimal? amount, string? invoiceDate, string? issuer, string? matchedRule, string? invoiceNumber,
        bool amountUncertain = false, bool issuerUncertain = false, bool invoiceNumberUncertain = false)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            UPDATE CachedDocuments
            SET IsInvoice = @isInvoice, InvoiceAmount = @amount, AmountUncertain = @amountUncertain, InvoiceDate = @invoiceDate,
                InvoiceIssuer = @issuer, IssuerUncertain = @issuerUncertain, MatchedRule = @matchedRule,
                InvoiceNumber = @invoiceNumber, InvoiceNumberUncertain = @invoiceNumberUncertain
            WHERE AccountId = @accountId AND Folder = @folder AND Uid = @uid AND AttachmentName = @attachmentName
              AND ClassifiedManually = 0
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
        cmd.Parameters.AddWithValue("@isInvoice", isInvoice ? 1 : 0);
        cmd.Parameters.AddWithValue("@amount", amount.HasValue ? amount.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("@invoiceDate", invoiceDate ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@issuer", issuer ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@matchedRule", matchedRule ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@invoiceNumber", invoiceNumber ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@amountUncertain", amountUncertain ? 1 : 0);
        cmd.Parameters.AddWithValue("@issuerUncertain", issuerUncertain ? 1 : 0);
        cmd.Parameters.AddWithValue("@invoiceNumberUncertain", invoiceNumberUncertain ? 1 : 0);
        return cmd.ExecuteNonQuery() > 0;
    }

    private const string KeyCondition =
        "AccountId = @accountId AND Folder = @folder AND Uid = @uid AND AttachmentName = @attachmentName";

    private const string SameContentCondition =
        $"ContentHash = (SELECT ContentHash FROM CachedDocuments WHERE {KeyCondition})";

    /// <summary>
    /// Marks a document and all copies of its content manually as invoice or non-invoice; reclassification
    /// no longer changes them.
    /// </summary>
    public void SetClassifiedManually(int accountId, string folder, uint uid, string attachmentName, bool isInvoice)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"""
            UPDATE CachedDocuments SET IsInvoice = @isInvoice, ClassifiedManually = 1
            WHERE ({KeyCondition}) OR {SameContentCondition}
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
        cmd.Parameters.AddWithValue("@isInvoice", isInvoice ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Sets the excluded state for a cached document and all copies of its content.
    /// </summary>
    public void SetExcluded(int accountId, string folder, uint uid, string attachmentName, bool isExcluded)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"""
            UPDATE CachedDocuments SET IsExcluded = @isExcluded
            WHERE ({KeyCondition}) OR {SameContentCondition}
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
        cmd.Parameters.AddWithValue("@isExcluded", isExcluded ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Records the export timestamp for a document and for all copies of its content not exported yet;
    /// copies exported earlier keep their date.
    /// </summary>
    public void SetExportedDate(int accountId, string folder, uint uid, string attachmentName, DateTime exportedDate)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"""
            UPDATE CachedDocuments SET ExportedDate = @exportedDate
            WHERE ({KeyCondition}) OR (ExportedDate IS NULL AND {SameContentCondition})
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
        cmd.Parameters.AddWithValue("@exportedDate", exportedDate.ToString("o"));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Invalidates all cached documents of a folder (used when its UidValidity changes).
    /// </summary>
    public void InvalidateCache(int accountId, string folder)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "DELETE FROM CachedDocuments WHERE AccountId = @accountId AND Folder = @folder";
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Moves the documents of an email to another folder and number, keeping classification, exclusion and
    /// export date (used when an Outlook email was moved). Documents already at the target are replaced.
    /// Returns the number of moved documents.
    /// </summary>
    public int MoveDocuments(int accountId, string fromFolder, uint fromUid, string toFolder, uint toUid)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            UPDATE OR REPLACE CachedDocuments SET Folder = @toFolder, Uid = @toUid
            WHERE AccountId = @accountId AND Folder = @fromFolder AND Uid = @fromUid
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@fromFolder", fromFolder);
        cmd.Parameters.AddWithValue("@fromUid", (long)fromUid);
        cmd.Parameters.AddWithValue("@toFolder", toFolder);
        cmd.Parameters.AddWithValue("@toUid", (long)toUid);
        return cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        if (_ownsConnection)
            _connection.Dispose();
    }
}
