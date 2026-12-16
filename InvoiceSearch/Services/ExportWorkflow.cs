using System.IO;
using InvoiceSearch.Data;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// Exports all invoices that are neither excluded nor exported yet. They are read from the database,
/// so that an open window does not export again what a command line run already exported.
/// </summary>
public sealed class ExportWorkflow(DocumentCacheRepository cache)
{
    private readonly List<string> _failures = [];

    /// <summary>A document was exported and marked as such.</summary>
    public event Action<InvoiceSearchResult>? DocumentExported;

    public int Exported { get; private set; }

    /// <summary>Invoices without cached content, which cannot be exported.</summary>
    public int WithoutContent { get; private set; }

    /// <summary>File name and reason of each failed export.</summary>
    public IReadOnlyList<string> Failures => _failures;

    public void Run(string exportPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportPath);

        var exportTime = DateTime.Now;
        var toExport = cache.GetAllCachedResults()
            .Where(r => r.IsInvoice && !r.IsExcluded && !r.ExportedDate.HasValue);

        foreach (var document in toExport)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var data = cache.GetAttachmentData(document.AccountId, document.Folder, document.Uid, document.AttachmentName);
            if (data is null || data.Length == 0)
            {
                WithoutContent++;
                continue;
            }

            try
            {
                AttachmentFileService.Export(exportPath, document.InvoiceDate, document.AttachmentName, data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _failures.Add($"{AttachmentFileService.SanitizeFileName(document.AttachmentName)}: {ex.Message}");
                continue;
            }

            cache.SetExportedDate(document.AccountId, document.Folder, document.Uid, document.AttachmentName, exportTime);
            Exported++;
            DocumentExported?.Invoke(document with { ExportedDate = exportTime });
        }
    }
}
