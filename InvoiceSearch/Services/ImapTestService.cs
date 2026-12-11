using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace InvoiceSearch.Services;

/// <summary>
/// Tests IMAP connectivity for email accounts using MailKit.
/// </summary>
public static class ImapTestService
{
    /// <summary>
    /// Tests the IMAP connection by connecting, authenticating, and disconnecting.
    /// Throws on failure so the caller can display the error message.
    /// </summary>
    public static async Task TestConnectionAsync(
        string imapServer,
        int imapPort,
        bool useSsl,
        string username,
        string password,
        CancellationToken cancellationToken = default)
    {
        using var client = new ImapClient();

        var socketOptions = useSsl
            ? SecureSocketOptions.SslOnConnect
            : SecureSocketOptions.StartTlsWhenAvailable;

        await client.ConnectAsync(imapServer, imapPort, socketOptions, cancellationToken);
        await client.AuthenticateAsync(username, password, cancellationToken);
        await client.DisconnectAsync(quit: true, cancellationToken);
    }

    /// <summary>
    /// Lists the full paths of all selectable folders of the account, INBOX first.
    /// </summary>
    public static async Task<IReadOnlyList<string>> GetFoldersAsync(
        string imapServer,
        int imapPort,
        bool useSsl,
        string username,
        string password,
        CancellationToken cancellationToken = default)
    {
        using var client = new ImapClient();

        var socketOptions = useSsl
            ? SecureSocketOptions.SslOnConnect
            : SecureSocketOptions.StartTlsWhenAvailable;

        await client.ConnectAsync(imapServer, imapPort, socketOptions, cancellationToken);
        await client.AuthenticateAsync(username, password, cancellationToken);

        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var ns in client.PersonalNamespaces)
            await CollectAsync(await client.GetFolderAsync(ns.Path, cancellationToken), names, cancellationToken);

        await client.DisconnectAsync(quit: true, cancellationToken);

        names.Remove(Models.EmailAccount.DefaultFolder);
        return [Models.EmailAccount.DefaultFolder, .. names];
    }

    private static async Task CollectAsync(IMailFolder folder, ISet<string> names, CancellationToken cancellationToken)
    {
        foreach (var sub in await folder.GetSubfoldersAsync(false, cancellationToken))
        {
            if (!sub.Attributes.HasFlag(FolderAttributes.NoSelect))
                names.Add(sub.FullName);

            await CollectAsync(sub, names, cancellationToken);
        }
    }
}
