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
            )
            """;
        cmd.ExecuteNonQuery();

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
            SELECT Id, DisplayName, EmailAddress, ImapServer, ImapPort, UseSsl, Username, EncryptedPassword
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
                EncryptedPassword = (byte[])reader[7]
            });
        }
        reader.Close();

        var folders = GetFoldersByAccount();
        return [.. accounts.Select(a => folders.TryGetValue(a.Id, out var list) ? a with { Folders = list } : a)];
    }

    private Dictionary<int, List<string>> GetFoldersByAccount()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT AccountId, Folder FROM AccountFolders ORDER BY Folder";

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

    private void ReplaceFolders(int accountId, IReadOnlyList<string> folders)
    {
        using (var delete = _connection.CreateCommand())
        {
            delete.CommandText = "DELETE FROM AccountFolders WHERE AccountId = @accountId";
            delete.Parameters.AddWithValue("@accountId", accountId);
            delete.ExecuteNonQuery();
        }

        foreach (var folder in folders.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct())
        {
            using var insert = _connection.CreateCommand();
            insert.CommandText = "INSERT INTO AccountFolders (AccountId, Folder) VALUES (@accountId, @folder)";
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
            INSERT INTO EmailAccounts (DisplayName, EmailAddress, ImapServer, ImapPort, UseSsl, Username, EncryptedPassword)
            VALUES (@displayName, @email, @server, @port, @ssl, @username, @password)
            """;
        AddAccountParameters(cmd, account);
        cmd.ExecuteNonQuery();

        using var idCmd = _connection.CreateCommand();
        idCmd.CommandText = "SELECT last_insert_rowid()";
        ReplaceFolders((int)(long)idCmd.ExecuteScalar()!, account.Folders);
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
                EncryptedPassword = @password
            WHERE Id = @id
            """;
        cmd.Parameters.AddWithValue("@id", account.Id);
        AddAccountParameters(cmd, account);
        cmd.ExecuteNonQuery();

        ReplaceFolders(account.Id, account.Folders);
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

        foreach (var table in new[] { "SearchState", "FolderSearchState", "AccountFolders" })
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
    public uint? GetLastSearchedUid(int accountId, string folder = EmailAccount.DefaultFolder)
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
    public void SetLastSearchedUid(int accountId, uint uid, string folder = EmailAccount.DefaultFolder)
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
    public uint? GetUidValidity(int accountId, string folder = EmailAccount.DefaultFolder)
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
    public void SetUidValidity(int accountId, uint uidValidity, string folder = EmailAccount.DefaultFolder)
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

    public void Dispose()
    {
        if (_ownsConnection)
            _connection.Dispose();
    }

    private static void AddAccountParameters(SqliteCommand cmd, EmailAccount account)
    {
        cmd.Parameters.AddWithValue("@displayName", account.DisplayName);
        cmd.Parameters.AddWithValue("@email", account.EmailAddress);
        cmd.Parameters.AddWithValue("@server", account.ImapServer);
        cmd.Parameters.AddWithValue("@port", account.ImapPort);
        cmd.Parameters.AddWithValue("@ssl", account.UseSsl ? 1 : 0);
        cmd.Parameters.AddWithValue("@username", account.Username);
        cmd.Parameters.AddWithValue("@password", account.EncryptedPassword);
    }
}
