using System.IO;
using System.Text;

namespace InvoiceSearch.Services;

/// <summary>
/// Decides which attachments are processed and extracts their text.
/// </summary>
public static class AttachmentTextExtractor
{
    /// <summary>
    /// Larger attachments are neither opened nor stored, but cached as unchecked. Invoices, even with
    /// attachments, rarely exceed a few MB, and most mail servers reject messages above 25 to 50 MB.
    /// </summary>
    public const int MaxAttachmentBytes = 50 * 1024 * 1024;

    private static readonly HashSet<string> s_textExtensions = [".txt", ".csv", ".html", ".htm", ".xml"];
    private static readonly Encoding s_strictUtf8 = new UTF8Encoding(false, throwOnInvalidBytes: true);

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
    /// Throws if the PDF is broken. Control characters are replaced, see <see cref="ReplaceControlCharacters"/>.
    /// </summary>
    public static string ExtractText(string fileName, byte[] data, string? charset)
        => ReplaceControlCharacters(IsPdf(fileName) ? PdfTextExtractor.ExtractText(data) : DecodeText(data, charset));

    /// <summary>
    /// Replaces control characters except line breaks and tabs by spaces. SQLite cuts stored text off at the
    /// first null character, which PdfPig yields e.g. for hyphens in invoice numbers; the other control
    /// characters carry no text for the model or the rules either.
    /// </summary>
    public static string ReplaceControlCharacters(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.Any(IsReplaced))
            return text;

        return string.Create(text.Length, text, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = IsReplaced(source[i]) ? ' ' : source[i];
        });
    }

    private static bool IsReplaced(char c) => char.IsControl(c) && c is not ('\t' or '\n' or '\r');

    /// <summary>
    /// Decodes text with the given charset. If it is missing or unknown (Outlook attachments never have one),
    /// the charset is detected: byte order mark, else valid UTF-8, else Windows-1252.
    /// </summary>
    public static string DecodeText(byte[] data, string? charset)
    {
        ArgumentNullException.ThrowIfNull(data);
        var encoding = GetEncoding(charset) ?? DetectEncoding(data);
        var preamble = encoding.GetPreamble();
        var start = preamble.Length > 0 && data.AsSpan().StartsWith(preamble) ? preamble.Length : 0;
        return encoding.GetString(data, start, data.Length - start);
    }

    private static Encoding? GetEncoding(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
            return null;

        try
        {
            return Encoding.GetEncoding(charset.Trim());
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static Encoding DetectEncoding(byte[] data)
    {
        if (data is [0xEF, 0xBB, 0xBF, ..])
            return Encoding.UTF8;
        if (data is [0xFF, 0xFE, ..])
            return Encoding.Unicode;
        if (data is [0xFE, 0xFF, ..])
            return Encoding.BigEndianUnicode;

        try
        {
            s_strictUtf8.GetCharCount(data);
            return Encoding.UTF8;
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1252);
        }
    }
}
