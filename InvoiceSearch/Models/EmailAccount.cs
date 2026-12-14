namespace InvoiceSearch.Models;

/// <summary>
/// Where the emails of an account come from.
/// </summary>
public enum AccountType
{
    Imap = 0,

    /// <summary>
    /// All accounts (stores) of a local Outlook profile, read via the Outlook object model.
    /// </summary>
    Outlook = 1
}

/// <summary>
/// Represents an email account configuration: an IMAP account or an Outlook profile.
/// </summary>
public sealed record EmailAccount
{
    /// <summary>
    /// Folder searched when none was chosen; also the folder older versions searched.
    /// </summary>
    public const string DefaultFolder = "INBOX";

    private static readonly string[] DefaultFolders = [DefaultFolder];

    public int Id { get; init; }
    public AccountType Type { get; init; } = AccountType.Imap;
    public string DisplayName { get; init; } = string.Empty;
    public string EmailAddress { get; init; } = string.Empty;
    public string ImapServer { get; init; } = string.Empty;
    public int ImapPort { get; init; } = 993;
    public bool UseSsl { get; init; } = true;
    public string Username { get; init; } = string.Empty;
    public byte[] EncryptedPassword { get; init; } = [];

    /// <summary>
    /// Name of the Outlook profile for <see cref="AccountType.Outlook"/>.
    /// </summary>
    public string OutlookProfile { get; init; } = string.Empty;

    /// <summary>
    /// Full paths of the IMAP folders to search.
    /// </summary>
    public IReadOnlyList<string> Folders { get; init; } = DefaultFolders;

    /// <summary>
    /// Outlook folder paths the user deselected. Outlook stores the exclusions rather than the
    /// selection, so that folders and accounts added later in Outlook are searched automatically.
    /// </summary>
    public IReadOnlyList<string> ExcludedFolders { get; init; } = [];

    public string TypeDisplayName => Type == AccountType.Outlook ? "Outlook-Profil" : "IMAP";

    /// <summary>
    /// Where the account is read from, for the account list.
    /// </summary>
    public string SourceDisplayName => Type == AccountType.Outlook ? OutlookProfile : $"{ImapServer}:{ImapPort}";
}
