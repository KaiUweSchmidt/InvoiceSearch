using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using InvoiceSearch.Data;
using InvoiceSearch.Models;
using InvoiceSearch.Services;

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
        if (HideDuplicatesBox.IsChecked == true && result.IsDuplicate) return false;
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

    private static string SimilaritySummary(bool unavailable)
        => unavailable ? $" {ManualDecisionIndex.UnavailableMessage(TextEmbeddingService.DefaultModel)}" : string.Empty;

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

        using var runLock = AcquireRunLock();
        if (runLock is null)
            return;

        _cts = new CancellationTokenSource();
        SetSearchingState(true);

        using var cacheRepo = new DocumentCacheRepository();
        using var ruleRepo = new ClassificationRuleRepository();
        SyncResultsWithCache(cacheRepo);

        var workflow = new SearchWorkflow(
            accountRepo, cacheRepo, new ClassificationService(progress: StatusProgress()),
            account => MailAccountSession.Open(account, accountRepo, cacheRepo),
            new TextEmbeddingService(progress: StatusProgress()));
        workflow.DocumentStored += AddOrReplaceResult;
        workflow.FolderInvalidated += RemoveResults;
        workflow.DocumentsRelocated += ApplyRelocations;

        try
        {
            await workflow.RunAsync(accounts, ruleRepo.GetAll(), StatusProgress(), _cts.Token);
            // Duplicates are only known from the database once all accounts were searched.
            SyncResultsWithCache(cacheRepo);

            StatusText.Text = $"Suche abgeschlossen – {InvoiceCount} Rechnung(en) gefunden."
                + SkippedSummary(workflow.UncheckedAttachments, workflow.PdfsWithoutText)
                + SimilaritySummary(workflow.SimilarityUnavailable);

            if (workflow.MissingFolders.Count > 0)
            {
                StatusText.Text += $" Ordner nicht gefunden: {string.Join(", ", workflow.MissingFolders)}.";
            }

            if (workflow.FailedAccounts.Count > 0)
            {
                StatusText.Text += $" {workflow.FailedAccounts.Count} Konto/Konten nicht vollständig durchsucht.";
                MessageBox.Show(
                    "Diese Konten konnten nicht vollständig durchsucht werden. Fehlende E-Mails werden bei der nächsten Suche nachgeholt.\n\n"
                        + string.Join("\n\n", workflow.FailedAccounts.Select(f => $"{f.AccountName}:\n{f.Reason}")),
                    "Suche unvollständig",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (OperationCanceledException)
        {
            SyncResultsWithCache(cacheRepo);
            StatusText.Text = $"Suche abgebrochen – {InvoiceCount} Rechnung(en) bisher gefunden."
                + SkippedSummary(workflow.UncheckedAttachments, workflow.PdfsWithoutText);
        }
        catch (ClassifierUnavailableException ex)
        {
            ShowClassifierUnavailable(ex, "Die Suche");
            StatusText.Text = "Suche abgebrochen – Klassifizierer nicht erreichbar. "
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

        using var runLock = AcquireRunLock();
        if (runLock is null)
            return;

        _cts = new CancellationTokenSource();
        SetSearchingState(true);

        using var cacheRepo = new DocumentCacheRepository();
        using var ruleRepo = new ClassificationRuleRepository();
        SyncResultsWithCache(cacheRepo);

        var workflow = new ReclassificationWorkflow(
            cacheRepo, new ClassificationService(progress: StatusProgress()),
            new TextEmbeddingService(progress: StatusProgress()));
        workflow.DocumentUpdated += AddOrReplaceResult;

        try
        {
            await workflow.RunAsync(ruleRepo.GetAll(), StatusProgress(), _cts.Token);
            StatusText.Text = $"Neuklassifizierung abgeschlossen – {InvoiceCount} Rechnung(en)."
                + SkippedSummary(workflow.UncheckedDocuments, workflow.WithoutText)
                + SimilaritySummary(workflow.SimilarityUnavailable);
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

        using var runLock = AcquireRunLock();
        if (runLock is null)
            return;

        using var cacheRepo = new DocumentCacheRepository();
        SyncResultsWithCache(cacheRepo);

        var workflow = new ExportWorkflow(cacheRepo);
        workflow.Run(settings.ExportPath);

        // The export date also reaches copies of the exported content, which the event does not report.
        SyncResultsWithCache(cacheRepo);
        var failed = workflow.Failures;
        _view.Refresh();
        StatusText.Text = failed.Count == 0
            ? $"{workflow.Exported} Rechnung(en) exportiert nach \"{settings.ExportPath}\"."
            : $"{workflow.Exported} Rechnung(en) exportiert, {failed.Count} fehlgeschlagen.";
        if (workflow.Duplicates > 0)
            StatusText.Text += $" {workflow.Duplicates} Dublette(n) bereits exportierter Rechnungen nur als exportiert markiert.";
        if (workflow.ForReview.Count > 0)
            StatusText.Text += $" {workflow.ForReview.Count} Rechnung(en) mit unplausiblem Rechnungsdatum im Ordner \"{AttachmentFileService.ReviewDirectory}\".";

        if (failed.Count > 0)
        {
            const int maxListed = 5;
            var details = string.Join("\n", failed.Take(maxListed));
            if (failed.Count > maxListed)
                details += $"\n… und {failed.Count - maxListed} weitere";

            MessageBox.Show(
                $"{workflow.Exported} Rechnung(en) exportiert, {failed.Count} fehlgeschlagen (nicht als exportiert markiert):\n\n{details}",
                "Export unvollständig",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private SynchronousProgress StatusProgress() => new(message => StatusText.Text = message);

    private static RunLock? AcquireRunLock()
    {
        var runLock = RunLock.TryAcquire(RunLock.DefaultPath);
        if (runLock is null)
        {
            MessageBox.Show(
                $"{RunLock.BusyMessage}\nBitte warten, bis dieser Lauf beendet ist.",
                "Anderer Lauf aktiv",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        return runLock;
    }

    /// <summary>
    /// Takes over what a command line run changed while the window was open. The list is only rebuilt if
    /// something differs, because that clears the selection.
    /// </summary>
    private void SyncResultsWithCache(DocumentCacheRepository cacheRepo)
    {
        var cached = cacheRepo.GetAllCachedResults();
        if (_results.Select(r => r with { DocumentText = string.Empty }).ToHashSet().SetEquals(cached))
            return;

        _results.Clear();
        foreach (var result in cached)
            _results.Add(result);
    }

    private void RemoveResults(int accountId, string folder)
    {
        for (var i = _results.Count - 1; i >= 0; i--)
        {
            if (_results[i].AccountId == accountId && _results[i].Folder == folder)
                _results.RemoveAt(i);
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
            UpdateCopies(result, r => r with { IsExcluded = exclude });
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
            UpdateCopies(result, r => r with { IsInvoice = isInvoice, ClassifiedManually = true });
        }

        _view.Refresh();
        StatusText.Text = isInvoice
            ? $"{selected.Count} Dokument(e) als Rechnung markiert."
            : $"{selected.Count} Dokument(e) als keine Rechnung markiert.";
    }

    /// <summary>
    /// Applies a manual decision to the document and to all copies of its content in the list, as the
    /// repository does in the database.
    /// </summary>
    private void UpdateCopies(InvoiceSearchResult result, Func<InvoiceSearchResult, InvoiceSearchResult> change)
    {
        for (var i = 0; i < _results.Count; i++)
        {
            if (_results[i].IsCopyOf(result))
                _results[i] = change(_results[i]);
        }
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

    private void OnFileMenuOpened(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender))
            return;

        using var cacheRepo = new DocumentCacheRepository();
        var available = cacheRepo.HasEmbeddings(TextEmbeddingService.DefaultModel);
        SimilarDocumentsMenuItem.IsEnabled = available;
        SimilarDocumentsMenuItem.ToolTip = available
            ? "Gruppen ähnlicher, anders eingestufter Dokumente gesammelt wie deine Entscheidung einordnen."
            : $"Noch keine Embeddings des Modells \"{TextEmbeddingService.DefaultModel}\" gespeichert. " +
              $"Neu klassifizieren berechnet sie, wenn Ollama das Modell hat (ollama pull {TextEmbeddingService.DefaultModel}).";
    }

    private void OnSimilarDocumentsClick(object sender, RoutedEventArgs e)
    {
        var window = new SimilarDocumentsWindow { Owner = this };
        window.DocumentsClassified += documents =>
        {
            foreach (var document in documents)
                UpdateCopies(document, r => r with { IsInvoice = document.IsInvoice, ClassifiedManually = true });
            _view.Refresh();
            StatusText.Text = $"{documents.Count} Dokument(e) wie ihr Vorbild eingeordnet.";
        };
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