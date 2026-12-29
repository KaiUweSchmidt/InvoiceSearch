using InvoiceSearch.Data;
using InvoiceSearch.Models;
using InvoiceSearch.Services;

namespace InvoiceSearch.CommandLine;

/// <summary>
/// Runs search, reclassification and export in this order without any dialog and maps the result to an
/// <see cref="ExitCode"/>. An aborted step ends the run.
/// </summary>
public sealed class HeadlessRunner(
    AccountRepository accounts,
    DocumentCacheRepository cache,
    ClassificationRuleRepository rules,
    IInvoiceClassifier classifier,
    Func<EmailAccount, IMailAccountSession> openAccount,
    string? savedExportPath,
    RunLog log,
    ITextEmbedder? embedder = null)
{
    private bool _partialFailure;

    public async Task<ExitCode> RunAsync(CommandLineOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        try
        {
            // Checked first, so that a long search does not end in an export that cannot work.
            var exportPath = options.ExportPath ?? savedExportPath;
            if (options.Export && string.IsNullOrWhiteSpace(exportPath))
            {
                log.Write("Abbruch: Kein Ablageort festgelegt. In der Oberfläche festlegen oder --export-path angeben.");
                return ExitCode.Aborted;
            }

            if (options.Search && !await SearchAsync(cancellationToken))
                return ExitCode.Aborted;
            if (options.Reclassify)
                await ReclassifyAsync(cancellationToken);
            if (options.Export)
                Export(exportPath!, cancellationToken);

            return _partialFailure ? ExitCode.PartialFailure : ExitCode.Success;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Write("Abbruch durch den Benutzer.");
        }
        catch (ClassifierUnavailableException ex)
        {
            log.Write($"Abbruch: Der Klassifizierer (Ollama) ist nicht erreichbar oder antwortet nicht: {ex.InnerException?.Message}");
        }
        catch (Exception ex)
        {
            log.Write($"Abbruch: {ex.GetType().Name}: {ex.Message}");
        }

        return ExitCode.Aborted;
    }

    private async Task<bool> SearchAsync(CancellationToken cancellationToken)
    {
        var accountList = accounts.GetAll();
        if (accountList.Count == 0)
        {
            log.Write("Abbruch: Keine E-Mail-Konten konfiguriert. Konten werden in der Oberfläche angelegt.");
            return false;
        }

        log.Write($"Suche gestartet, {accountList.Count} Konto/Konten.");
        var workflow = new SearchWorkflow(accounts, cache, classifier, openAccount, embedder);
        workflow.DocumentStored += document =>
        {
            if (document.IsInvoice && document.IsInvoiceDateImplausible)
                log.Write($"Rechnungsdatum unplausibel: {Describe(document)}");
        };
        await workflow.RunAsync(accountList, rules.GetAll(), new SynchronousProgress(log.Write), cancellationToken);

        log.Write($"Suche abgeschlossen: {workflow.InvoicesFound} neue Rechnung(en), "
            + $"{workflow.UncheckedAttachments} Anhang/Anhänge nicht geprüft, {workflow.PdfsWithoutText} PDF(s) ohne Text übersprungen.");
        foreach (var folder in workflow.MissingFolders)
            log.Write($"Ordner nicht gefunden: {folder}");
        foreach (var failure in workflow.FailedAccounts)
            log.Write($"Konto nicht durchsucht: {failure.AccountName}: {failure.Reason}");

        if (workflow.FailedAccounts.Count == accountList.Count)
        {
            log.Write("Abbruch: Kein Konto konnte durchsucht werden.");
            return false;
        }

        _partialFailure |= workflow.UncheckedAttachments > 0 || workflow.MissingFolders.Count > 0 || workflow.FailedAccounts.Count > 0;
        return true;
    }

    private async Task ReclassifyAsync(CancellationToken cancellationToken)
    {
        log.Write("Neuklassifizierung gestartet.");
        var workflow = new ReclassificationWorkflow(cache, classifier, embedder);
        await workflow.RunAsync(rules.GetAll(), new SynchronousProgress(log.Write), cancellationToken);

        log.Write($"Neuklassifizierung abgeschlossen: {workflow.Updated} Dokument(e) klassifiziert, "
            + $"{workflow.UncheckedDocuments} nicht geprüft, {workflow.WithoutText} ohne Text übersprungen.");
        _partialFailure |= workflow.UncheckedDocuments > 0;
    }

    private void Export(string exportPath, CancellationToken cancellationToken)
    {
        log.Write($"Export gestartet nach \"{exportPath}\".");
        var workflow = new ExportWorkflow(cache);
        workflow.Run(exportPath, cancellationToken);

        foreach (var failure in workflow.Failures)
            log.Write($"Export fehlgeschlagen: {failure}");
        foreach (var document in workflow.ForReview)
            log.Write($"Rechnungsdatum unplausibel, exportiert nach \"{AttachmentFileService.ReviewDirectory}\": {Describe(document)}");
        log.Write($"Export abgeschlossen: {workflow.Exported} Rechnung(en) exportiert, {workflow.Failures.Count} fehlgeschlagen, "
            + $"{workflow.WithoutContent} ohne gespeicherten Inhalt übersprungen, "
            + $"{workflow.Duplicates} Dublette(n) bereits exportierter Rechnungen nur markiert, "
            + $"{workflow.ForReview.Count} wegen unplausiblem Rechnungsdatum nach \"{AttachmentFileService.ReviewDirectory}\".");
        _partialFailure |= workflow.Failures.Count > 0;
    }

    private static string Describe(InvoiceSearchResult document) =>
        $"Aussteller \"{document.InvoiceIssuer ?? document.From}\", Rechnungsdatum {document.InvoiceDate}, "
        + $"Mail-Eingang {document.ReceivedDate:yyyy-MM-dd}, Datei \"{document.AttachmentName}\"";
}
