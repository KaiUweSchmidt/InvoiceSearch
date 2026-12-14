using System.IO;
using Microsoft.Data.Sqlite;

namespace InvoiceSearch.Data;

/// <summary>
/// Opens SQLite connections with the settings all repositories rely on.
/// </summary>
public static class SqliteDatabase
{
    /// <summary>
    /// Opens the application database under %LocalAppData%\InvoiceSearch\accounts.db.
    /// </summary>
    public static SqliteConnection OpenDefault()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var folder = Path.Combine(appData, "InvoiceSearch");
        Directory.CreateDirectory(folder);

        return Open(Path.Combine(folder, "accounts.db"));
    }

    /// <summary>
    /// Opens a connection with foreign key enforcement, which SQLite disables by default;
    /// without it the ON DELETE CASCADE clauses have no effect.
    /// </summary>
    public static SqliteConnection Open(string dataSource)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = dataSource,
            ForeignKeys = true
        };

        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        return connection;
    }

    /// <summary>
    /// Adds a column to a table created by an older version, keeping existing rows.
    /// </summary>
    public static void EnsureColumn(SqliteConnection connection, string table, string column, string definition)
    {
        ArgumentNullException.ThrowIfNull(connection);

        using (var check = connection.CreateCommand())
        {
            check.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = @column";
            check.Parameters.AddWithValue("@column", column);
            if ((long)check.ExecuteScalar()! > 0)
                return;
        }

        using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        alter.ExecuteNonQuery();
    }
}
