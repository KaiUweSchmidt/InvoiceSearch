using System.Collections.ObjectModel;
using System.Windows;
using InvoiceSearch.Models;
using InvoiceSearch.Services;

namespace InvoiceSearch;

/// <summary>
/// Dialog for adding or editing an IMAP account or an Outlook profile, with mandatory connection test.
/// </summary>
public partial class AccountDialog : Window
{
    private readonly int _accountId;
    private readonly EmailAccount? _existing;
    private readonly ObservableCollection<FolderChoice> _folders = [];

    /// <summary>
    /// The resulting account after a successful save, or <c>null</c> if cancelled.
    /// </summary>
    public EmailAccount? ResultAccount { get; private set; }

    public AccountDialog(EmailAccount? existing = null)
    {
        InitializeComponent();
        FolderList.ItemsSource = _folders;
        _existing = existing;

        foreach (var profile in OutlookProfiles.GetProfileNames())
            OutlookProfileBox.Items.Add(profile);
        OutlookProfileBox.Text = OutlookProfiles.GetDefaultProfileName() ?? string.Empty;

        if (existing is not null)
        {
            _accountId = existing.Id;
            DisplayNameBox.Text = existing.DisplayName;

            if (existing.Type == AccountType.Outlook)
            {
                OutlookProfileBox.Text = existing.OutlookProfile;
            }
            else
            {
                EmailAddressBox.Text = existing.EmailAddress;
                ImapServerBox.Text = existing.ImapServer;
                ImapPortBox.Text = existing.ImapPort.ToString();
                UseSslBox.IsChecked = existing.UseSsl;
                UsernameBox.Text = existing.Username;
                PasswordBox.Password = CredentialProtector.Unprotect(existing.EncryptedPassword);
            }
        }

        AccountTypeBox.SelectedIndex = existing?.Type == AccountType.Outlook ? 1 : 0;
        ShowAccountType();
    }

    private bool IsOutlook => AccountTypeBox.SelectedIndex == 1;

    private void OnAccountTypeChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        // Also raised while InitializeComponent builds the window.
        if (ImapPanel is null || FolderList is null)
            return;

        ShowAccountType();
    }

    /// <summary>
    /// Shows the fields of the selected type. The folder list means the selected folders for IMAP and
    /// the deselected ones for Outlook, so it starts from the stored state of that type.
    /// </summary>
    private void ShowAccountType()
    {
        ImapPanel.Visibility = IsOutlook ? Visibility.Collapsed : Visibility.Visible;
        OutlookPanel.Visibility = IsOutlook ? Visibility.Visible : Visibility.Collapsed;

        _folders.Clear();
        if (IsOutlook)
        {
            IReadOnlyList<string> excluded = _existing?.Type == AccountType.Outlook ? _existing.ExcludedFolders : [];
            foreach (var folder in excluded)
                _folders.Add(new FolderChoice(folder, false));
        }
        else
        {
            IReadOnlyList<string> selected = _existing?.Type == AccountType.Imap ? _existing.Folders : [EmailAccount.DefaultFolder];
            foreach (var folder in selected)
                _folders.Add(new FolderChoice(folder, true));
        }
    }

    private bool TryReadOutlookProfile(out string profile)
    {
        profile = OutlookProfileBox.Text.Trim();
        if (profile.Length > 0)
            return true;

        MessageBox.Show(
            "Bitte ein Outlook-Profil auswählen.",
            "Validierung",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        return false;
    }

    private void LoadOutlookFolders()
    {
        if (!TryReadOutlookProfile(out var profile))
            return;

        IsEnabled = false;
        try
        {
            using var session = OutlookSession.Open(profile);
            var names = session.GetMailFolders().Select(f => f.Path).ToList();

            var excluded = _folders.Where(f => !f.IsSelected).Select(f => f.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _folders.Clear();

            // A deselected folder Outlook no longer lists stays visible, so the exclusion is kept.
            foreach (var name in names.Concat(excluded).Distinct(StringComparer.OrdinalIgnoreCase))
                _folders.Add(new FolderChoice(name, !excluded.Contains(name)));
        }
        catch (OutlookUnavailableException ex)
        {
            MessageBox.Show(ex.Message, "Ordner laden", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private void SaveOutlook()
    {
        if (!TryReadOutlookProfile(out var profile))
            return;

        IsEnabled = false;
        try
        {
            OutlookSession.Open(profile).Dispose();

            ResultAccount = new EmailAccount
            {
                Id = _accountId,
                Type = AccountType.Outlook,
                DisplayName = DisplayNameBox.Text.Trim() is { Length: > 0 } name ? name : $"Outlook ({profile})",
                OutlookProfile = profile,
                Folders = [],
                ExcludedFolders = [.. _folders.Where(f => !f.IsSelected).Select(f => f.Name)]
            };

            MessageBox.Show("Verbindung zu Outlook erfolgreich!", "Verbindungstest", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
        }
        catch (OutlookUnavailableException ex)
        {
            MessageBox.Show(ex.Message, "Verbindungstest", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsEnabled = true;
        }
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
        if (IsOutlook)
        {
            LoadOutlookFolders();
            return;
        }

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
        if (IsOutlook)
        {
            SaveOutlook();
            return;
        }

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
