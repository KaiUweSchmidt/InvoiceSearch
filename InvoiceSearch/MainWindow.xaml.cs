using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using InvoiceSearch.Data;
using InvoiceSearch.Models;
using InvoiceSearch.Services;
using MailKit;

namespace InvoiceSearch;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private readonly ObservableCollection<InvoiceSearchResult> _results = [];
    private ICollectionView _view = null!;
    private CancellationTokenSource? _cts;

    public MainWindow()
    {
        InitializeComponent();
        WindowPlacementService.Restore(this);

        _view = CollectionViewSource.GetDefaultView(_results);
        _view.Filter = FilterResult;
        ResultsGrid.ItemsSource = _view;

        LoadCachedResults();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        WindowPlacementService.Save(this);
        base.OnClosing(e);
    }

    private bool FilterResult(object obj)
    {
        if (obj is not InvoiceSearchResult result) return false;
        if (ShowNonInvoicesBox.IsChecked != true && !result.IsInvoice) return false;
        if (HideExcludedBox.IsChecked == true && result.IsExcluded) return false;
        if (HideExportedBox.IsChecked == true && result.ExportedDate.HasValue) return false;
        return true;
    }

    private void LoadCachedResults()
    {
        using var cacheRepo = new DocumentCacheRepository();
        var cached = cacheRepo.GetAllCachedResults();

        foreach (var result in cached)
        {
            _results.Add(result);
        }

        if (_results.Count > 0)
        {
            var others = _results.Count - InvoiceCount;
            StatusText.Text = others == 0
                ? $"{InvoiceCount} Rechnung(en) aus Cache geladen."
                : $"{InvoiceCount} Rechnung(en) und {others} weitere(s) Dokument(e) aus Cache geladen.";
            UpdateButtonStates();
        }
    }

    private int InvoiceCount => _results.Count(r => r.IsInvoice);

    private static string SkippedSummary(int uncheckedCount, int withoutText)
    {
        var parts = new List<string>();
        if (uncheckedCount > 0)
            parts.Add($"{uncheckedCount} Anhang/Anhänge nicht geprüft");
        if (withoutText > 0)
            parts.Add($"{withoutText} PDF(s) ohne Text übersprungen");
        return parts.Count == 0 ? string.Empty : $" {string.Join(", ", parts)}.";
    }

    private void AddOrReplaceResult(InvoiceSearchResult result)
    {
        for (var i = 0; i < _results.Count; i++)
        {
            var existing = _results[i];
            if (existing.AccountId == result.AccountId && existing.Folder == result.Folder && existing.Uid == result.Uid
                && existing.AttachmentName == result.AttachmentName)
            {
                _results[i] = result;
                return;
            }
        }

        _results.Add(result);
    }

    private void ApplyRelocations(int accountId, IReadOnlyList<OutlookRelocation> relocations)
    {
        foreach (var relocation in relocations)
        {
            for (var i = 0; i < _results.Count; i++)
            {
                var result = _results[i];
                if (result.AccountId == accountId && result.Folder == relocation.FromFolder && result.Uid == relocation.FromUid)
                    _results[i] = result with { Folder = relocation.ToFolder, Uid = relocation.ToUid };
            }
        }
    }

    private static void ShowClassifierUnavailable(ClassifierUnavailableException ex, string action)
    {
        MessageBox.Show(
            $"Der Klassifizierer (Ollama) ist nicht erreichbar oder antwortet nicht:\n{ex.InnerException?.Message}\n\n" +
            $"{action} wurde abgebrochen. Bitte prüfen, ob Ollama läuft (http://localhost:11434).",
            "Klassifizierer nicht erreichbar",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e)
    {
        using var accountRepo = new AccountRepository();
        var accounts = accountRepo.GetAll();

        if (accounts.Count == 0)
        {
            MessageBox.Show(
                "Keine E-Mail-Konten konfiguriert.\nBitte zuerst unter Datei → Konten ein Konto anlegen.",
                "Keine Konten",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        _cts = new CancellationTokenSource();
        SetSearchingState(true);

        var progress = new Progress<string>(message => StatusText.Text = message);
        var classifier = new ClassificationService();
        using var cacheRepo = new DocumentCacheRepository();
        using var ruleRepo = new ClassificationRuleRepository();
        var rules = ruleRepo.GetAll();
        var uncheckedCount = 0;
        var pdfsWithoutText = 0;
        var missingFolders = new List<string>();

        try
        {
            foreach (var account in accounts)
            {
                if (account.Type == AccountType.Outlook)
                    StatusText.Text = $"Öffne Outlook-Profil \"{account.OutlookProfile}\"...";

                using var outlook = account.Type == AccountType.Outlook ? OutlookSession.Open(account.OutlookProfile) : null;
                var folders = outlook is null
                    ? account.Folders
                    : OutlookFolders.SelectForSearch(outlook.GetMailFolders().Select(f => f.Path), account.ExcludedFolders);

                foreach (var folder in folders)
                {
                    var lastUid = accountRepo.GetLastSearchedUid(account.Id, folder);
                    var uidValidity = accountRepo.GetUidValidity(account.Id, folder);
                    IMailFolderSearch searchService = outlook is null
                        ? new MailSearchService()
                        : new OutlookSearchService(outlook, accountRepo, cacheRepo);
                    var cacheInvalidated = false;

                    // Must run before the first document of this search is saved, otherwise it would delete it.
                    void InvalidateCacheIfUidValidityChanged()
                    {
                        if (!searchService.UidValidityChanged || cacheInvalidated)
                            return;

                        cacheRepo.InvalidateCache(account.Id, folder);
                        for (var i = _results.Count - 1; i >= 0; i--)
                        {
                            if (_results[i].AccountId == account.Id && _results[i].Folder == folder)
                                _results.RemoveAt(i);
                        }

                        cacheInvalidated = true;
                    }

                    try
                    {
                        await foreach (var doc in searchService.SearchAccountAsync(
                            account, folder, classifier, rules, lastUid, uidValidity, progress, _cts.Token))
                        {
                            InvalidateCacheIfUidValidityChanged();
                            cacheRepo.SaveCachedDocument(doc);
                            AddOrReplaceResult(doc.ToSearchResult());
                        }
                    }
                    catch (FolderNotFoundException)
                    {
                        missingFolders.Add($"{account.DisplayName}: {folder}");
                    }
                    finally
                    {
                        uncheckedCount += searchService.UncheckedAttachments;
                        pdfsWithoutText += searchService.PdfsWithoutText;
                        InvalidateCacheIfUidValidityChanged();

                        if (searchService is OutlookSearchService outlookSearch)
                            ApplyRelocations(account.Id, outlookSearch.Relocations);

                        // Only emails whose attachments were all processed count; with a new UidValidity
                        // the old UID is meaningless, so start from scratch if nothing was completed.
                        if (searchService.LastProcessedUid.HasValue)
                        {
                            accountRepo.SetLastSearchedUid(account.Id, folder, searchService.LastProcessedUid.Value);
                        }
                        else if (searchService.UidValidityChanged)
                        {
                            accountRepo.SetLastSearchedUid(account.Id, folder, 0);
                        }

                        if (searchService.UidValidity.HasValue)
                        {
                            accountRepo.SetUidValidity(account.Id, folder, searchService.UidValidity.Value);
                        }
                    }
                }
            }

            StatusText.Text = $"Suche abgeschlossen – {InvoiceCount} Rechnung(en) gefunden."
                + SkippedSummary(uncheckedCount, pdfsWithoutText);

            if (missingFolders.Count > 0)
            {
                StatusText.Text += $" Ordner nicht gefunden: {string.Join(", ", missingFolders)}.";
            }
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = $"Suche abgebrochen – {InvoiceCount} Rechnung(en) bisher gefunden."
                + SkippedSummary(uncheckedCount, pdfsWithoutText);
        }
        catch (ClassifierUnavailableException ex)
        {
            ShowClassifierUnavailable(ex, "Die Suche");
            StatusText.Text = "Suche abgebrochen – Klassifizierer nicht erreichbar. "
                + "Nicht geprüfte E-Mails werden bei der nächsten Suche erneut verarbeitet.";
        }
        catch (OutlookUnavailableException ex)
        {
            MessageBox.Show(ex.Message, "Outlook nicht verfügbar", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = "Suche abgebrochen – Outlook nicht verfügbar. "
                + "Nicht geprüfte E-Mails werden bei der nächsten Suche erneut verarbeitet.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Fehler bei der Suche:\n{ex.Message}",
                "Fehler",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            StatusText.Text = "Fehler bei der Suche.";
        }
        finally
        {
            SetSearchingState(false);
            _cts.Dispose();
            _cts = null;
        }
    }

    private async void OnReclassifyClick(object sender, RoutedEventArgs e)
    {
        if (_results.Count == 0)
            return;

        _cts = new CancellationTokenSource();
        SetSearchingState(true);

        using var cacheRepo = new DocumentCacheRepository();
        using var ruleRepo = new ClassificationRuleRepository();
        var reclassifier = new DocumentReclassifier(new ClassificationService(), cacheRepo);
        var rules = ruleRepo.GetAll();
        var toReclassify = _results.Where(r => !r.ClassifiedManually).ToList();
        var uncheckedCount = 0;
        var withoutText = 0;

        try
        {
            var total = toReclassify.Count;

            for (var i = 0; i < total; i++)
            {
                var result = toReclassify[i];
                _cts.Token.ThrowIfCancellationRequested();
                StatusText.Text = $"Klassifiziere \"{result.AttachmentName}\" neu ({i + 1}/{total})...";

                var outcome = await reclassifier.ReclassifyAsync(result, rules, _cts.Token);
                switch (outcome.Outcome)
                {
                    case DocumentReclassifier.Outcome.NoText:
                        withoutText++;
                        break;
                    case DocumentReclassifier.Outcome.Unchecked:
                        uncheckedCount++;
                        break;
                    case DocumentReclassifier.Outcome.Updated:
                        AddOrReplaceResult(outcome.Updated!);
                        break;
                }
            }
            StatusText.Text = $"Neuklassifizierung abgeschlossen – {InvoiceCount} Rechnung(en)."
                + SkippedSummary(uncheckedCount, withoutText);
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = $"Neuklassifizierung abgebrochen – {InvoiceCount} Rechnung(en) bisher.";
        }
        catch (ClassifierUnavailableException ex)
        {
            ShowClassifierUnavailable(ex, "Die Neuklassifizierung");
            StatusText.Text = "Neuklassifizierung abgebrochen – Klassifizierer nicht erreichbar.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Fehler bei der Neuklassifizierung:\n{ex.Message}",
                "Fehler",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            StatusText.Text = "Fehler bei der Neuklassifizierung.";
        }
        finally
        {
            SetSearchingState(false);
            _cts.Dispose();
            _cts = null;
        }
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        var settings = new AppSettingsService().Load();
        if (string.IsNullOrWhiteSpace(settings.ExportPath))
        {
            MessageBox.Show(
                "Bitte zuerst einen Ablageort festlegen (Datei → Ablageort festlegen…).",
                "Kein Ablageort",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        using var cacheRepo = new DocumentCacheRepository();
        var exportTime = DateTime.Now;
        var exported = 0;
        var failed = new List<string>();

        var toExport = _results
            .Where(r => r.IsInvoice && !r.IsExcluded && !r.ExportedDate.HasValue)
            .ToList();

        foreach (var result in toExport)
        {
            var data = cacheRepo.GetAttachmentData(result.AccountId, result.Folder, result.Uid, result.AttachmentName);
            if (data is null || data.Length == 0)
                continue;

            try
            {
                AttachmentFileService.Export(settings.ExportPath, result.InvoiceDate, result.AttachmentName, data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                failed.Add($"{AttachmentFileService.SanitizeFileName(result.AttachmentName)}: {ex.Message}");
                continue;
            }

            cacheRepo.SetExportedDate(result.AccountId, result.Folder, result.Uid, result.AttachmentName, exportTime);

            var index = _results.IndexOf(result);
            if (index >= 0)
            {
                _results[index] = result with { ExportedDate = exportTime };
            }

            exported++;
        }

        _view.Refresh();
        StatusText.Text = failed.Count == 0
            ? $"{exported} Rechnung(en) exportiert nach \"{settings.ExportPath}\"."
            : $"{exported} Rechnung(en) exportiert, {failed.Count} fehlgeschlagen.";

        if (failed.Count > 0)
        {
            const int maxListed = 5;
            var details = string.Join("\n", failed.Take(maxListed));
            if (failed.Count > maxListed)
                details += $"\n… und {failed.Count - maxListed} weitere";

            MessageBox.Show(
                $"{exported} Rechnung(en) exportiert, {failed.Count} fehlgeschlagen (nicht als exportiert markiert):\n\n{details}",
                "Export unvollständig",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void OnExcludeClick(object sender, RoutedEventArgs e) => SetSelectedExcluded(true);

    private void OnIncludeClick(object sender, RoutedEventArgs e) => SetSelectedExcluded(false);

    private void SetSelectedExcluded(bool exclude)
    {
        var selected = ResultsGrid.SelectedItems.Cast<InvoiceSearchResult>().ToList();
        if (selected.Count == 0)
            return;

        using var cacheRepo = new DocumentCacheRepository();
        foreach (var result in selected)
        {
            cacheRepo.SetExcluded(result.AccountId, result.Folder, result.Uid, result.AttachmentName, exclude);

            var index = _results.IndexOf(result);
            if (index >= 0)
            {
                _results[index] = result with { IsExcluded = exclude };
            }
        }

        _view.Refresh();
        StatusText.Text = exclude
            ? $"{selected.Count} Dokument(e) ausgeschlossen."
            : $"{selected.Count} Dokument(e) eingeschlossen.";
    }

    private void OnMarkInvoiceClick(object sender, RoutedEventArgs e) => SetSelectedInvoice(true);

    private void OnMarkNoInvoiceClick(object sender, RoutedEventArgs e) => SetSelectedInvoice(false);

    private void SetSelectedInvoice(bool isInvoice)
    {
        var selected = ResultsGrid.SelectedItems.Cast<InvoiceSearchResult>().ToList();
        if (selected.Count == 0)
            return;

        using var cacheRepo = new DocumentCacheRepository();
        foreach (var result in selected)
        {
            cacheRepo.SetClassifiedManually(result.AccountId, result.Folder, result.Uid, result.AttachmentName, isInvoice);
            AddOrReplaceResult(result with { IsInvoice = isInvoice, ClassifiedManually = true });
        }

        _view.Refresh();
        StatusText.Text = isInvoice
            ? $"{selected.Count} Dokument(e) als Rechnung markiert."
            : $"{selected.Count} Dokument(e) als keine Rechnung markiert.";
    }

    private void OnOpenAttachmentClick(object sender, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not InvoiceSearchResult result)
            return;

        if (!AttachmentFileService.IsOpenable(result.AttachmentName))
        {
            MessageBox.Show(
                $"Der Anhang \"{AttachmentFileService.SanitizeFileName(result.AttachmentName)}\" wird aus Sicherheitsgründen nicht geöffnet.\n" +
                "Geöffnet werden nur PDF- und Textdateien (.pdf, .txt).",
                "Anhang nicht geöffnet",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        using var cacheRepo = new DocumentCacheRepository();
        var data = cacheRepo.GetAttachmentData(result.AccountId, result.Folder, result.Uid, result.AttachmentName);

        if (data is null || data.Length == 0)
        {
            MessageBox.Show(
                "Anhang nicht im Cache verfügbar.",
                "Fehler",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var tempFile = AttachmentFileService.WriteForOpening(
            Path.Combine(Path.GetTempPath(), "InvoiceSearch"), result.AttachmentName, data);

        Process.Start(new ProcessStartInfo(tempFile) { UseShellExecute = true });
    }

    private void OnSetExportPathClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Ablageort für Rechnungen wählen"
        };

        var settingsService = new AppSettingsService();
        var settings = settingsService.Load();
        if (!string.IsNullOrWhiteSpace(settings.ExportPath))
        {
            dialog.InitialDirectory = settings.ExportPath;
        }

        if (dialog.ShowDialog(this) == true)
        {
            settingsService.Save(settings with { ExportPath = dialog.FolderName });
            StatusText.Text = $"Ablageort festgelegt: {dialog.FolderName}";
        }
    }

    private void OnClassificationRulesClick(object sender, RoutedEventArgs e)
    {
        var window = new ClassificationRulesWindow { Owner = this };
        window.ShowDialog();
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        InvoiceColumn.Visibility = ShowNonInvoicesBox.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        _view.Refresh();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void OnAccountsClick(object sender, RoutedEventArgs e)
    {
        var window = new AccountsWindow { Owner = this };
        window.ShowDialog();
    }

    private void OnExitClick(object sender, RoutedEventArgs e) => Close();

    private void SetSearchingState(bool isSearching)
    {
        SearchButton.IsEnabled = !isSearching;
        ReclassifyButton.IsEnabled = !isSearching && _results.Count > 0;
        ExportButton.IsEnabled = !isSearching && _results.Count > 0;
        CancelButton.IsEnabled = isSearching;
        SearchProgress.Visibility = isSearching ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateButtonStates()
    {
        ReclassifyButton.IsEnabled = _results.Count > 0;
        ExportButton.IsEnabled = _results.Count > 0;
    }
}