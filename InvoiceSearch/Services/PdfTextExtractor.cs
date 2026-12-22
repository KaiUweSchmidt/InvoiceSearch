using System.Text;
using UglyToad.PdfPig;

namespace InvoiceSearch.Services;

/// <summary>
/// Extracts text content from PDF byte arrays using PdfPig.
/// </summary>
public static class PdfTextExtractor
{
    /// <summary>
    /// File names of the invoice XML embedded in ZUGFeRD 1/2, Factur-X and XRechnung-in-PDF documents.
    /// </summary>
    private static readonly HashSet<string> s_eInvoiceFileNames = new(
        ["factur-x.xml", "zugferd-invoice.xml", "xrechnung.xml"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Upper limit for the decoded size of all streams of one PDF (cross-reference streams, page content, fonts,
    /// embedded files).
    /// Real invoices stay far below; a "zip bomb" (a few KB that inflate to GB) is stopped here.
    /// </summary>
    public const long MaxDecodedBytes = 256L * 1024 * 1024;

    /// <summary>
    /// Extracts all text from a PDF document.
    /// Returns an empty string if the PDF contains no text; throws if the PDF is broken or its streams
    /// decode to more than <see cref="MaxDecodedBytes"/> (see also <see cref="XrefStreamGuard"/>).
    /// </summary>
    public static string ExtractText(byte[] pdfData)
    {
        ArgumentNullException.ThrowIfNull(pdfData);

        using var document = Open(pdfData);
        var sb = new StringBuilder();

        foreach (var page in document.GetPages())
        {
            sb.AppendLine(page.Text);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Returns the text of the invoice XML embedded in a ZUGFeRD/Factur-X PDF, or <c>null</c> if there is none.
    /// Only the file name decides; whether the XML is a readable e-invoice is up to <see cref="EInvoiceReader"/>.
    /// Never throws: a broken, oversized or overly compressed PDF or embedded file simply yields <c>null</c>.
    /// </summary>
    public static string? ExtractEmbeddedEInvoice(byte[] pdfData)
    {
        ArgumentNullException.ThrowIfNull(pdfData);

        // The cache may hold attachments stored before the size limit existed.
        if (pdfData.Length > AttachmentTextExtractor.MaxAttachmentBytes)
            return null;

        try
        {
            using var document = Open(pdfData);
            if (!document.Advanced.TryGetEmbeddedFiles(out var files))
                return null;

            var file = files.FirstOrDefault(f =>
                s_eInvoiceFileNames.Contains(f.Name ?? string.Empty)
                || s_eInvoiceFileNames.Contains(f.FileSpecification ?? string.Empty));

            // Embedded files come from arbitrary senders: anything beyond the e-invoice limit is not read.
            if (file is null || file.Memory.Length > EInvoiceReader.MaxCharacters)
                return null;

            return AttachmentTextExtractor.DecodeText(file.Memory.ToArray(), charset: null);
        }
        catch (Exception)
        {
            // PdfPig throws various exception types for broken documents.
            return null;
        }
    }

    private static PdfDocument Open(byte[] pdfData)
    {
        var filterProvider = new LimitedFilterProvider(MaxDecodedBytes);
        XrefStreamGuard.Check(pdfData, filterProvider);
        return PdfDocument.Open(pdfData, new ParsingOptions { FilterProvider = filterProvider });
    }
}
