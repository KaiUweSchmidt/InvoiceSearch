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

    private void EnsureSchema()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS CachedDocuments (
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
                PRIMARY KEY (AccountId, Uid, AttachmentName),
                FOREIGN KEY (AccountId) REFERENCES EmailAccounts(Id) ON DELETE CASCADE
            )
            """;
        cmd.ExecuteNonQuery();

        EnsureColumn("CachedDocuments", "MatchedRule", "TEXT");
        // Older versions cached invoices only, so existing rows are invoices.
        EnsureColumn("CachedDocuments", "IsInvoice", "INTEGER NOT NULL DEFAULT 1");
        EnsureColumn("CachedDocuments", "ClassifiedManually", "INTEGER NOT NULL DEFAULT 0");
    }

    /// <summary>
    /// Adds a column to a table created by an older version, keeping existing rows.
    /// </summary>
    private void EnsureColumn(string table, string column, string definition)
    {
        using (var check = _connection.CreateCommand())
        {
            check.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = @column";
            check.Parameters.AddWithValue("@column", column);
            if ((long)check.ExecuteScalar()! > 0)
                return;
        }

        using var alter = _connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        alter.ExecuteNonQuery();
    }

    /// <summary>
    /// Saves or updates a cached document with all data. A manual invoice/non-invoice decision
    /// of an existing row is kept.
    /// </summary>
    public void SaveCachedDocument(CachedDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO CachedDocuments
                (AccountId, Uid, AttachmentName, DocumentText, AttachmentData,
                 "From", ReceivedDate, Subject, InvoiceAmount, InvoiceDate, InvoiceIssuer, IsExcluded, ExportedDate, MatchedRule,
                 IsInvoice, ClassifiedManually)
            VALUES
                (@accountId, @uid, @attachmentName, @documentText, @attachmentData,
                 @from, @receivedDate, @subject, @amount, @invoiceDate, @issuer, @isExcluded, @exportedDate, @matchedRule,
                 @isInvoice, @classifiedManually)
            ON CONFLICT(AccountId, Uid, AttachmentName) DO UPDATE SET
                DocumentText = @documentText,
                AttachmentData = @attachmentData,
                InvoiceAmount = @amount,
                InvoiceDate = @invoiceDate,
                InvoiceIssuer = @issuer,
                MatchedRule = @matchedRule,
                IsInvoice = CASE WHEN ClassifiedManually = 1 THEN IsInvoice ELSE @isInvoice END
            """;
        cmd.Parameters.AddWithValue("@accountId", doc.AccountId);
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
        cmd.Parameters.AddWithValue("@isExcluded", doc.IsExcluded ? 1 : 0);
        cmd.Parameters.AddWithValue("@exportedDate", doc.ExportedDate.HasValue ? doc.ExportedDate.Value.ToString("o") : DBNull.Value);
        cmd.Parameters.AddWithValue("@matchedRule", doc.MatchedRule ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@isInvoice", doc.IsInvoice ? 1 : 0);
        cmd.Parameters.AddWithValue("@classifiedManually", doc.ClassifiedManually ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Returns all cached documents (invoices and non-invoices) as display DTOs ordered by date descending.
    /// </summary>
    public List<InvoiceSearchResult> GetAllCachedResults()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT AccountId, Uid, "From", ReceivedDate, Subject, AttachmentName,
                   InvoiceAmount, InvoiceDate, InvoiceIssuer, IsExcluded, ExportedDate, MatchedRule,
                   IsInvoice, ClassifiedManually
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
                Uid = (uint)reader.GetInt64(1),
                From = reader.GetString(2),
                ReceivedDate = DateTime.TryParse(reader.GetString(3), out var dt) ? dt : DateTime.MinValue,
                Subject = reader.GetString(4),
                AttachmentName = reader.GetString(5),
                InvoiceAmount = reader.IsDBNull(6) ? null : reader.GetDecimal(6),
                InvoiceDate = reader.IsDBNull(7) ? null : reader.GetString(7),
                InvoiceIssuer = reader.IsDBNull(8) ? null : reader.GetString(8),
                IsExcluded = reader.GetInt32(9) != 0,
                ExportedDate = reader.IsDBNull(10) ? null : DateTime.TryParse(reader.GetString(10), out var ed) ? ed : null,
                MatchedRule = reader.IsDBNull(11) ? null : reader.GetString(11),
                IsInvoice = reader.GetInt32(12) != 0,
                ClassifiedManually = reader.GetInt32(13) != 0
            });
        }

        return results;
    }

    /// <summary>
    /// Returns the document text for offline reclassification.
    /// </summary>
    public string? GetDocumentText(int accountId, uint uid, string attachmentName)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT DocumentText FROM CachedDocuments
            WHERE AccountId = @accountId AND Uid = @uid AND AttachmentName = @attachmentName
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>
    /// Returns the cached attachment data for export or opening.
    /// </summary>
    public byte[]? GetAttachmentData(int accountId, uint uid, string attachmentName)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT AttachmentData FROM CachedDocuments
            WHERE AccountId = @accountId AND Uid = @uid AND AttachmentName = @attachmentName
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
        return cmd.ExecuteScalar() as byte[];
    }

    /// <summary>
    /// Updates classification fields after reclassification. Callers skip manually classified documents.
    /// </summary>
    public void UpdateClassification(int accountId, uint uid, string attachmentName,
        bool isInvoice, decimal? amount, string? invoiceDate, string? issuer, string? matchedRule)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            UPDATE CachedDocuments
            SET IsInvoice = @isInvoice, InvoiceAmount = @amount, InvoiceDate = @invoiceDate,
                InvoiceIssuer = @issuer, MatchedRule = @matchedRule
            WHERE AccountId = @accountId AND Uid = @uid AND AttachmentName = @attachmentName
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
        cmd.Parameters.AddWithValue("@isInvoice", isInvoice ? 1 : 0);
        cmd.Parameters.AddWithValue("@amount", amount.HasValue ? amount.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("@invoiceDate", invoiceDate ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@issuer", issuer ?? (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@matchedRule", matchedRule ?? (object)DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Marks a document manually as invoice or non-invoice; reclassification no longer changes it.
    /// </summary>
    public void SetClassifiedManually(int accountId, uint uid, string attachmentName, bool isInvoice)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            UPDATE CachedDocuments SET IsInvoice = @isInvoice, ClassifiedManually = 1
            WHERE AccountId = @accountId AND Uid = @uid AND AttachmentName = @attachmentName
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
        cmd.Parameters.AddWithValue("@isInvoice", isInvoice ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Sets the excluded state for a cached document.
    /// </summary>
    public void SetExcluded(int accountId, uint uid, string attachmentName, bool isExcluded)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            UPDATE CachedDocuments SET IsExcluded = @isExcluded
            WHERE AccountId = @accountId AND Uid = @uid AND AttachmentName = @attachmentName
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
        cmd.Parameters.AddWithValue("@isExcluded", isExcluded ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Records the export timestamp for a document.
    /// </summary>
    public void SetExportedDate(int accountId, uint uid, string attachmentName, DateTime exportedDate)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            UPDATE CachedDocuments SET ExportedDate = @exportedDate
            WHERE AccountId = @accountId AND Uid = @uid AND AttachmentName = @attachmentName
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.Parameters.AddWithValue("@attachmentName", attachmentName);
        cmd.Parameters.AddWithValue("@exportedDate", exportedDate.ToString("o"));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Invalidates all cached documents for an account (used when UidValidity changes).
    /// </summary>
    public void InvalidateCache(int accountId)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "DELETE FROM CachedDocuments WHERE AccountId = @accountId";
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        if (_ownsConnection)
            _connection.Dispose();
    }
}
