using InvoiceSearch.Models;
using Microsoft.Data.Sqlite;

namespace InvoiceSearch.Data;

/// <summary>
/// Provides CRUD operations for email accounts stored in a local SQLite database.
/// </summary>
public sealed class AccountRepository : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly bool _ownsConnection;

    public AccountRepository()
    {
        _connection = SqliteDatabase.OpenDefault();
        _ownsConnection = true;
        EnsureSchema();
    }

    /// <summary>
    /// Creates a repository using an existing open connection (for testing).
    /// </summary>
    public AccountRepository(SqliteConnection connection)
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
            CREATE TABLE IF NOT EXISTS SearchState (
                AccountId INTEGER PRIMARY KEY,
                LastSearchedUid INTEGER NOT NULL DEFAULT 0,
                UidValidity INTEGER NOT NULL DEFAULT 0,
                FOREIGN KEY (AccountId) REFERENCES EmailAccounts(Id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS AccountFolders (
                AccountId INTEGER NOT NULL,
                Folder TEXT NOT NULL,
                PRIMARY KEY (AccountId, Folder),
                FOREIGN KEY (AccountId) REFERENCES EmailAccounts(Id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS AccountExcludedFolders (
                AccountId INTEGER NOT NULL,
                Folder TEXT NOT NULL,
                PRIMARY KEY (AccountId, Folder),
                FOREIGN KEY (AccountId) REFERENCES EmailAccounts(Id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS OutlookItems (
                AccountId INTEGER NOT NULL,
                Folder TEXT NOT NULL,
                EntryId TEXT NOT NULL,
                Uid INTEGER NOT NULL,
                PRIMARY KEY (AccountId, Folder, EntryId),
                FOREIGN KEY (AccountId) REFERENCES EmailAccounts(Id) ON DELETE CASCADE
            )
            """;
        cmd.ExecuteNonQuery();

        SqliteDatabase.EnsureColumn(_connection, "EmailAccounts", "AccountType", "INTEGER NOT NULL DEFAULT 0");
        SqliteDatabase.EnsureColumn(_connection, "EmailAccounts", "OutlookProfile", "TEXT NOT NULL DEFAULT ''");
        SqliteDatabase.EnsureColumn(_connection, "OutlookItems", "MessageId", "TEXT NOT NULL DEFAULT ''");
        using (var index = _connection.CreateCommand())
        {
            index.CommandText = "CREATE INDEX IF NOT EXISTS IX_OutlookItems_MessageId ON OutlookItems (AccountId, MessageId)";
            index.ExecuteNonQuery();
        }
        MigrateSearchStatePerFolder();
    }

    /// <summary>
    /// The search state used to be stored per account, which only ever searched the INBOX. When the
    /// per-folder table is created for the first time, the old state becomes the state of the INBOX.
    /// The old table is kept untouched.
    /// </summary>
    private void MigrateSearchStatePerFolder()
    {
        using (var check = _connection.CreateCommand())
        {
            check.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'FolderSearchState'";
            if ((long)check.ExecuteScalar()! > 0)
                return;
        }

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE FolderSearchState (
                AccountId INTEGER NOT NULL,
                Folder TEXT NOT NULL,
                LastSearchedUid INTEGER NOT NULL DEFAULT 0,
                UidValidity INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (AccountId, Folder),
                FOREIGN KEY (AccountId) REFERENCES EmailAccounts(Id) ON DELETE CASCADE
            );
            INSERT INTO FolderSearchState (AccountId, Folder, LastSearchedUid, UidValidity)
            SELECT AccountId, @inbox, LastSearchedUid, UidValidity FROM SearchState
            """;
        cmd.Parameters.AddWithValue("@inbox", EmailAccount.DefaultFolder);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Returns all stored email accounts.
    /// </summary>
    public List<EmailAccount> GetAll()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, DisplayName, EmailAddress, ImapServer, ImapPort, UseSsl, Username, EncryptedPassword,
                   AccountType, OutlookProfile
            FROM EmailAccounts
            ORDER BY DisplayName
            """;

        var accounts = new List<EmailAccount>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            accounts.Add(new EmailAccount
            {
                Id = reader.GetInt32(0),
                DisplayName = reader.GetString(1),
                EmailAddress = reader.GetString(2),
                ImapServer = reader.GetString(3),
                ImapPort = reader.GetInt32(4),
                UseSsl = reader.GetBoolean(5),
                Username = reader.GetString(6),
                EncryptedPassword = (byte[])reader[7],
                Type = (AccountType)reader.GetInt32(8),
                OutlookProfile = reader.GetString(9)
            });
        }
        reader.Close();

        var folders = GetFoldersByAccount("AccountFolders");
        var excluded = GetFoldersByAccount("AccountExcludedFolders");
        return
        [
            .. accounts.Select(a => a with
            {
                Folders = folders.TryGetValue(a.Id, out var list) ? list : a.Folders,
                ExcludedFolders = excluded.TryGetValue(a.Id, out var ex) ? ex : []
            })
        ];
    }

    private Dictionary<int, List<string>> GetFoldersByAccount(string table)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"SELECT AccountId, Folder FROM {table} ORDER BY Folder";

        var result = new Dictionary<int, List<string>>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetInt32(0);
            if (!result.TryGetValue(id, out var list))
                result[id] = list = [];
            list.Add(reader.GetString(1));
        }

        return result;
    }

    private void ReplaceFolders(int accountId, EmailAccount account)
    {
        ReplaceFolders("AccountFolders", accountId, account.Folders);
        ReplaceFolders("AccountExcludedFolders", accountId, account.ExcludedFolders);
    }

    private void ReplaceFolders(string table, int accountId, IReadOnlyList<string> folders)
    {
        using (var delete = _connection.CreateCommand())
        {
            delete.CommandText = $"DELETE FROM {table} WHERE AccountId = @accountId";
            delete.Parameters.AddWithValue("@accountId", accountId);
            delete.ExecuteNonQuery();
        }

        foreach (var folder in folders.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct())
        {
            using var insert = _connection.CreateCommand();
            insert.CommandText = $"INSERT INTO {table} (AccountId, Folder) VALUES (@accountId, @folder)";
            insert.Parameters.AddWithValue("@accountId", accountId);
            insert.Parameters.AddWithValue("@folder", folder);
            insert.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Inserts a new email account.
    /// </summary>
    public void Add(EmailAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO EmailAccounts
                (DisplayName, EmailAddress, ImapServer, ImapPort, UseSsl, Username, EncryptedPassword, AccountType, OutlookProfile)
            VALUES (@displayName, @email, @server, @port, @ssl, @username, @password, @type, @profile)
            """;
        AddAccountParameters(cmd, account);
        cmd.ExecuteNonQuery();

        using var idCmd = _connection.CreateCommand();
        idCmd.CommandText = "SELECT last_insert_rowid()";
        ReplaceFolders((int)(long)idCmd.ExecuteScalar()!, account);
    }

    /// <summary>
    /// Updates an existing email account by Id.
    /// </summary>
    public void Update(EmailAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            UPDATE EmailAccounts SET
                DisplayName = @displayName,
                EmailAddress = @email,
                ImapServer = @server,
                ImapPort = @port,
                UseSsl = @ssl,
                Username = @username,
                EncryptedPassword = @password,
                AccountType = @type,
                OutlookProfile = @profile
            WHERE Id = @id
            """;
        cmd.Parameters.AddWithValue("@id", account.Id);
        AddAccountParameters(cmd, account);
        cmd.ExecuteNonQuery();

        ReplaceFolders(account.Id, account);
    }

    /// <summary>
    /// Deletes an email account with its folders, search states and cached documents by Id.
    /// </summary>
    public void Delete(int id)
    {
        using var deleteCache = _connection.CreateCommand();
        deleteCache.CommandText = "DELETE FROM CachedDocuments WHERE AccountId = @id";
        deleteCache.Parameters.AddWithValue("@id", id);
        deleteCache.ExecuteNonQuery();

        foreach (var table in new[] { "SearchState", "FolderSearchState", "AccountFolders", "AccountExcludedFolders", "OutlookItems" })
        {
            using var deleteState = _connection.CreateCommand();
            deleteState.CommandText = $"DELETE FROM {table} WHERE AccountId = @id";
            deleteState.Parameters.AddWithValue("@id", id);
            deleteState.ExecuteNonQuery();
        }

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "DELETE FROM EmailAccounts WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Returns the last processed IMAP UID of a folder, or <c>null</c> if no search has been recorded.
    /// </summary>
    public uint? GetLastSearchedUid(int accountId, string folder)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT LastSearchedUid FROM FolderSearchState WHERE AccountId = @accountId AND Folder = @folder";
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);
        var result = cmd.ExecuteScalar();
        return result is long uid ? (uint)uid : null;
    }

    /// <summary>
    /// Stores the last processed IMAP UID of a folder (upsert).
    /// </summary>
    public void SetLastSearchedUid(int accountId, string folder, uint uid)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO FolderSearchState (AccountId, Folder, LastSearchedUid, UidValidity)
            VALUES (@accountId, @folder, @uid, 0)
            ON CONFLICT(AccountId, Folder) DO UPDATE SET LastSearchedUid = @uid
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);
        cmd.Parameters.AddWithValue("@uid", (long)uid);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Returns the stored UidValidity of a folder, or <c>null</c> if not set.
    /// </summary>
    public uint? GetUidValidity(int accountId, string folder)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT UidValidity FROM FolderSearchState WHERE AccountId = @accountId AND Folder = @folder";
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);
        var result = cmd.ExecuteScalar();
        return result is long val and > 0 ? (uint)val : null;
    }

    /// <summary>
    /// Stores the UidValidity of a folder (upsert).
    /// </summary>
    public void SetUidValidity(int accountId, string folder, uint uidValidity)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO FolderSearchState (AccountId, Folder, LastSearchedUid, UidValidity)
            VALUES (@accountId, @folder, 0, @uidValidity)
            ON CONFLICT(AccountId, Folder) DO UPDATE SET UidValidity = @uidValidity
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);
        cmd.Parameters.AddWithValue("@uidValidity", (long)uidValidity);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Returns the numbers assigned to the Outlook items of a folder, keyed by EntryID. Outlook items
    /// have no IMAP UID, so each gets a number when first seen; cache and search state then work as for IMAP.
    /// </summary>
    public Dictionary<string, uint> GetOutlookItemUids(int accountId, string folder)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT EntryId, Uid FROM OutlookItems WHERE AccountId = @accountId AND Folder = @folder";
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@folder", folder);

        var result = new Dictionary<string, uint>(StringComparer.Ordinal);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result[reader.GetString(0)] = (uint)reader.GetInt64(1);
        return result;
    }

    /// <summary>
    /// Stores newly assigned numbers of Outlook items in one transaction.
    /// </summary>
    public void AddOutlookItemUids(int accountId, string folder, IEnumerable<KeyValuePair<string, uint>> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        using var transaction = _connection.BeginTransaction();
        foreach (var (entryId, uid) in items)
        {
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                INSERT INTO OutlookItems (AccountId, Folder, EntryId, Uid)
                VALUES (@accountId, @folder, @entryId, @uid)
                """;
            cmd.Parameters.AddWithValue("@accountId", accountId);
            cmd.Parameters.AddWithValue("@folder", folder);
            cmd.Parameters.AddWithValue("@entryId", entryId);
            cmd.Parameters.AddWithValue("@uid", (long)uid);
            cmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <summary>
    /// Stores the Internet message IDs of the Outlook items of a folder where none is stored yet
    /// (new items and items numbered before the column existed).
    /// </summary>
    public void SetOutlookItemMessageIds(int accountId, string folder, IEnumerable<KeyValuePair<string, string>> messageIdsByEntryId)
    {
        ArgumentNullException.ThrowIfNull(messageIdsByEntryId);

        using var transaction = _connection.BeginTransaction();
        foreach (var (entryId, messageId) in messageIdsByEntryId)
        {
            if (string.IsNullOrEmpty(messageId))
                continue;

            using var cmd = _connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                UPDATE OutlookItems SET MessageId = @messageId
                WHERE AccountId = @accountId AND Folder = @folder AND EntryId = @entryId AND MessageId = ''
                """;
            cmd.Parameters.AddWithValue("@accountId", accountId);
            cmd.Parameters.AddWithValue("@folder", folder);
            cmd.Parameters.AddWithValue("@entryId", entryId);
            cmd.Parameters.AddWithValue("@messageId", messageId);
            cmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    /// <summary>
    /// Returns the folder and number of other Outlook items of the account with the same Internet message ID
    /// whose processing is complete. Such an item is the same email, moved or copied in Outlook.
    /// </summary>
    public List<(string Folder, uint Uid)> FindProcessedOutlookItems(int accountId, string messageId, string excludedEntryId)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT o.Folder, o.Uid FROM OutlookItems o
            JOIN FolderSearchState s ON s.AccountId = o.AccountId AND s.Folder = o.Folder
            WHERE o.AccountId = @accountId AND o.MessageId = @messageId AND o.EntryId <> @entryId
              AND o.Uid <= s.LastSearchedUid
            ORDER BY o.Folder, o.Uid
            """;
        cmd.Parameters.AddWithValue("@accountId", accountId);
        cmd.Parameters.AddWithValue("@messageId", messageId);
        cmd.Parameters.AddWithValue("@entryId", excludedEntryId);

        var result = new List<(string, uint)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add((reader.GetString(0), (uint)reader.GetInt64(1)));
        return result;
    }

    public void Dispose()
    {
        if (_ownsConnection)
            _connection.Dispose();
    }

    private static void AddAccountParameters(SqliteCommand cmd, EmailAccount account)
    {
        cmd.Parameters.AddWithValue("@type", (int)account.Type);
        cmd.Parameters.AddWithValue("@profile", account.OutlookProfile);
        cmd.Parameters.AddWithValue("@displayName", account.DisplayName);
        cmd.Parameters.AddWithValue("@email", account.EmailAddress);
        cmd.Parameters.AddWithValue("@server", account.ImapServer);
        cmd.Parameters.AddWithValue("@port", account.ImapPort);
        cmd.Parameters.AddWithValue("@ssl", account.UseSsl ? 1 : 0);
        cmd.Parameters.AddWithValue("@username", account.Username);
        cmd.Parameters.AddWithValue("@password", account.EncryptedPassword);
    }
}
