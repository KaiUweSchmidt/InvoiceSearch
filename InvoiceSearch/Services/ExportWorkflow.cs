using System.IO;
using InvoiceSearch.Data;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// Exports all invoices that are neither excluded nor exported yet. They are read from the database,
/// so that an open window does not export again what a command line run already exported.
/// Each content is exported once: a copy of content that is already exported, e.g. the same invoice
/// received in another account, is only marked with the export date of that copy.
/// </summary>
public sealed class ExportWorkflow(DocumentCacheRepository cache)
{
    private readonly List<string> _failures = [];
    private readonly List<InvoiceSearchResult> _forReview = [];

    /// <summary>A document was exported or marked as exported duplicate.</summary>
    public event Action<InvoiceSearchResult>? DocumentExported;

    public int Exported { get; private set; }

    /// <summary>Copies of already exported content, marked as exported without writing a file.</summary>
    public int Duplicates { get; private set; }

    /// <summary>Invoices without cached content, which cannot be exported.</summary>
    public int WithoutContent { get; private set; }

    /// <summary>
    /// Invoices with an implausible invoice date, exported to <see cref="AttachmentFileService.ReviewDirectory"/>
    /// instead of the month folder of their (probably misread) date.
    /// </summary>
    public IReadOnlyList<InvoiceSearchResult> ForReview => _forReview;

    /// <summary>File name and reason of each failed export.</summary>
    public IReadOnlyList<string> Failures => _failures;

    public void Run(string exportPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportPath);

        var exportTime = DateTime.Now;
        var all = cache.GetAllCachedResults();
        var exportedContent = all
            .Where(r => r.ContentHash is not null && r.ExportedDate.HasValue)
            .GroupBy(r => r.ContentHash!)
            .ToDictionary(g => g.Key, g => g.Min(r => r.ExportedDate!.Value));
        var toExport = all
            .Where(r => r.IsInvoice && !r.IsExcluded && !r.ExportedDate.HasValue)
            .OrderBy(r => r.IsDuplicate);

        foreach (var document in toExport)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (document.ContentHash is not null && exportedContent.TryGetValue(document.ContentHash, out var exportedDate))
            {
                cache.SetExportedDate(document.AccountId, document.Folder, document.Uid, document.AttachmentName, exportedDate);
                Duplicates++;
                DocumentExported?.Invoke(document with { ExportedDate = exportedDate });
                continue;
            }

            var data = cache.GetAttachmentData(document.AccountId, document.Folder, document.Uid, document.AttachmentName);
            if (data is null || data.Length == 0)
            {
                WithoutContent++;
                continue;
            }

            try
            {
                if (document.IsInvoiceDateImplausible)
                    AttachmentFileService.WriteToDirectory(
                        Path.Combine(exportPath, AttachmentFileService.ReviewDirectory), document.AttachmentName, data);
                else
                    AttachmentFileService.Export(exportPath, document.InvoiceDate, document.AttachmentName, data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _failures.Add($"{AttachmentFileService.SanitizeFileName(document.AttachmentName)}: {ex.Message}");
                continue;
            }

            cache.SetExportedDate(document.AccountId, document.Folder, document.Uid, document.AttachmentName, exportTime);
            if (document.ContentHash is not null)
                exportedContent[document.ContentHash] = exportTime;
            Exported++;
            if (document.IsInvoiceDateImplausible)
                _forReview.Add(document);
            DocumentExported?.Invoke(document with { ExportedDate = exportTime });
        }
    }
}
