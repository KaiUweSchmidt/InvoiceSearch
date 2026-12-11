using System.Collections.ObjectModel;
using System.Windows;
using InvoiceSearch.Models;
using InvoiceSearch.Services;

namespace InvoiceSearch;

/// <summary>
/// Dialog for adding or editing an email account with mandatory IMAP connection test.
/// </summary>
public partial class AccountDialog : Window
{
    private readonly int _accountId;
    private readonly ObservableCollection<FolderChoice> _folders = [];

    /// <summary>
    /// The resulting account after a successful save, or <c>null</c> if cancelled.
    /// </summary>
    public EmailAccount? ResultAccount { get; private set; }

    public AccountDialog(EmailAccount? existing = null)
    {
        InitializeComponent();
        FolderList.ItemsSource = _folders;

        if (existing is not null)
        {
            _accountId = existing.Id;
            DisplayNameBox.Text = existing.DisplayName;
            EmailAddressBox.Text = existing.EmailAddress;
            ImapServerBox.Text = existing.ImapServer;
            ImapPortBox.Text = existing.ImapPort.ToString();
            UseSslBox.IsChecked = existing.UseSsl;
            UsernameBox.Text = existing.Username;
            PasswordBox.Password = CredentialProtector.Unprotect(existing.EncryptedPassword);
        }

        foreach (var folder in existing?.Folders ?? [EmailAccount.DefaultFolder])
            _folders.Add(new FolderChoice(folder, true));
    }

    private bool TryReadConnection(out int port)
    {
        port = 0;
        if (string.IsNullOrWhiteSpace(ImapServerBox.Text) ||
            string.IsNullOrWhiteSpace(UsernameBox.Text) ||
            string.IsNullOrWhiteSpace(PasswordBox.Password))
        {
            MessageBox.Show(
                "Bitte füllen Sie alle Pflichtfelder aus (IMAP-Server, Benutzername, Passwort).",
                "Validierung",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        if (!int.TryParse(ImapPortBox.Text, out port) || port is < 1 or > 65535)
        {
            MessageBox.Show(
                "Bitte geben Sie einen gültigen Port ein (1–65535).",
                "Validierung",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        return true;
    }

    private async void OnLoadFoldersClick(object sender, RoutedEventArgs e)
    {
        if (!TryReadConnection(out var port))
            return;

        IsEnabled = false;
        try
        {
            var names = await ImapTestService.GetFoldersAsync(
                ImapServerBox.Text.Trim(), port, UseSslBox.IsChecked == true,
                UsernameBox.Text.Trim(), PasswordBox.Password);

            var selected = _folders.Where(f => f.IsSelected).Select(f => f.Name).ToHashSet();
            _folders.Clear();

            // A selected folder the server no longer lists stays visible so the user can deselect it.
            foreach (var name in names.Concat(selected).Distinct())
                _folders.Add(new FolderChoice(name, selected.Contains(name)));
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Ordner konnten nicht geladen werden:\n{ex.Message}",
                "Ordner laden",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (!TryReadConnection(out var port))
            return;

        var selectedFolders = _folders.Where(f => f.IsSelected).Select(f => f.Name).ToList();
        if (selectedFolders.Count == 0)
        {
            MessageBox.Show(
                "Bitte wählen Sie mindestens einen Ordner aus.",
                "Validierung",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var useSsl = UseSslBox.IsChecked == true;
        var server = ImapServerBox.Text.Trim();
        var username = UsernameBox.Text.Trim();
        var password = PasswordBox.Password;

        IsEnabled = false;
        try
        {
            await ImapTestService.TestConnectionAsync(server, port, useSsl, username, password);

            ResultAccount = new EmailAccount
            {
                Id = _accountId,
                DisplayName = DisplayNameBox.Text.Trim(),
                EmailAddress = EmailAddressBox.Text.Trim(),
                ImapServer = server,
                ImapPort = port,
                UseSsl = useSsl,
                Username = username,
                EncryptedPassword = CredentialProtector.Protect(password),
                Folders = selectedFolders
            };

            MessageBox.Show(
                "Verbindung erfolgreich!",
                "Login-Test",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Verbindung fehlgeschlagen:\n{ex.Message}",
                "Login-Test",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}

/// <summary>
/// A folder in the selection list of <see cref="AccountDialog"/>.
/// </summary>
public sealed class FolderChoice(string name, bool isSelected)
{
    public string Name { get; } = name;
    public bool IsSelected { get; set; } = isSelected;
}
