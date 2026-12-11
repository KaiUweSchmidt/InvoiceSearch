using System.IO;
using System.Text;

namespace InvoiceSearch.Services;

/// <summary>
/// Decides which attachments are processed and extracts their text.
/// </summary>
public static class AttachmentTextExtractor
{
    private static readonly HashSet<string> s_textExtensions = [".txt", ".csv", ".html", ".htm", ".xml"];

    static AttachmentTextExtractor()
    {
        // Charsets such as windows-1252 are only available with the code pages provider.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static bool IsPdf(string? fileName)
        => string.Equals(Path.GetExtension(fileName), ".pdf", StringComparison.OrdinalIgnoreCase);

    public static bool IsSupported(string? fileName)
        => IsPdf(fileName) || s_textExtensions.Contains(Path.GetExtension(fileName)?.ToLowerInvariant() ?? string.Empty);

    /// <summary>
    /// Extracts the text of a PDF or decodes a text attachment with the charset of its MIME part.
    /// Throws if the PDF is broken.
    /// </summary>
    public static string ExtractText(string fileName, byte[] data, string? charset)
        => IsPdf(fileName) ? PdfTextExtractor.ExtractText(data) : DecodeText(data, charset);

    /// <summary>
    /// Decodes text with the given charset, falling back to UTF-8 if it is missing or unknown.
    /// </summary>
    public static string DecodeText(byte[] data, string? charset)
    {
        ArgumentNullException.ThrowIfNull(data);
        return GetEncoding(charset).GetString(data);
    }

    private static Encoding GetEncoding(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
            return Encoding.UTF8;

        try
        {
            return Encoding.GetEncoding(charset.Trim());
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }
}
