namespace InvoiceSearch.Models;

/// <summary>
/// Represents an email account configuration for IMAP access.
/// </summary>
public sealed record EmailAccount
{
    /// <summary>
    /// Folder searched when none was chosen; also the folder older versions searched.
    /// </summary>
    public const string DefaultFolder = "INBOX";

    private static readonly string[] DefaultFolders = [DefaultFolder];

    public int Id { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string EmailAddress { get; init; } = string.Empty;
    public string ImapServer { get; init; } = string.Empty;
    public int ImapPort { get; init; } = 993;
    public bool UseSsl { get; init; } = true;
    public string Username { get; init; } = string.Empty;
    public byte[] EncryptedPassword { get; init; } = [];

    /// <summary>
    /// Full paths of the folders to search.
    /// </summary>
    public IReadOnlyList<string> Folders { get; init; } = DefaultFolders;
}
