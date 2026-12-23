using System.Globalization;
using System.IO;
using System.Text;

namespace InvoiceSearch.Services;

/// <summary>
/// Writes cached attachments to disk for export and for opening them.
/// Attachment names come from arbitrary senders and are never used as paths directly.
/// </summary>
public static class AttachmentFileService
{
    /// <summary>
    /// Name used when an attachment name is empty or consists only of characters that are removed.
    /// </summary>
    public const string FallbackFileName = "Anhang";

    /// <summary>
    /// Directory name for invoices without a recognizable invoice date.
    /// </summary>
    public const string UnknownDateDirectory = "Unbekannt";

    /// <summary>
    /// Directory name for invoices with an implausible invoice date, which cannot be sorted into a month.
    /// </summary>
    public const string ReviewDirectory = "Zu prüfen";

    private const int MaxFileNameLength = 120;
    private const int MaxExtensionLength = 16;

    private static readonly string[] s_germanMonths =
        ["Januar", "Februar", "März", "April", "Mai", "Juni",
         "Juli", "August", "September", "Oktober", "November", "Dezember"];

    // HTML, XML and CSV are processed too, but opening them would run sender content in a browser or Excel.
    private static readonly HashSet<string> s_openableExtensions =
        new([".pdf", ".txt"], StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan s_openFolderMaxAge = TimeSpan.FromDays(1);

    private static readonly HashSet<string> s_reservedNames = new(
        ["CON", "PRN", "AUX", "NUL",
         "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
         "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
         "CONIN$", "CONOUT$"],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Reduces an untrusted attachment name to a safe file name without any directory part.
    /// </summary>
    public static string SanitizeFileName(string? attachmentName)
    {
        if (string.IsNullOrWhiteSpace(attachmentName))
            return FallbackFileName;

        // Both separators count, independent of the OS the name was created on.
        var lastSeparator = attachmentName.LastIndexOfAny(['/', '\\']);
        var name = attachmentName[(lastSeparator + 1)..];

        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            sb.Append(IsInvalidFileNameChar(c) ? '_' : c);
        }

        name = sb.ToString().Trim(' ', '.');
        if (name.Length == 0 || name.All(c => c == '_'))
            return FallbackFileName;

        var dotIndex = name.IndexOf('.');
        var baseName = (dotIndex < 0 ? name : name[..dotIndex]).TrimEnd(' ');
        if (s_reservedNames.Contains(baseName))
            name = "_" + name;

        return LimitLength(name);
    }

    /// <summary>
    /// Returns the export subdirectory for an invoice date, e.g. <c>2026\01 Januar</c>,
    /// or <see cref="UnknownDateDirectory"/> if the date cannot be parsed.
    /// </summary>
    public static string GetExportSubdirectory(string? invoiceDate)
    {
        if (!string.IsNullOrWhiteSpace(invoiceDate) &&
            DateTime.TryParse(invoiceDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            var month = $"{date.Month:00} {s_germanMonths[date.Month - 1]}";
            return Path.Combine(date.Year.ToString("0000", CultureInfo.InvariantCulture), month);
        }

        return UnknownDateDirectory;
    }

    /// <summary>
    /// Writes an attachment into the year/month folder below <paramref name="exportRoot"/>
    /// without overwriting existing files. Returns the full path of the written file.
    /// </summary>
    public static string Export(string exportRoot, string? invoiceDate, string? attachmentName, byte[] data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exportRoot);

        var targetDir = Path.Combine(exportRoot, GetExportSubdirectory(invoiceDate));
        return WriteToDirectory(targetDir, attachmentName, data);
    }

    /// <summary>
    /// Indicates whether an attachment may be opened with the associated application.
    /// </summary>
    public static bool IsOpenable(string? attachmentName) =>
        s_openableExtensions.Contains(Path.GetExtension(SanitizeFileName(attachmentName)));

    /// <summary>
    /// Writes an attachment into a new, unique subfolder of <paramref name="tempRoot"/>
    /// so that it can be opened, after removing subfolders older than one day.
    /// Returns the full path of the written file.
    /// </summary>
    public static string WriteForOpening(string tempRoot, string? attachmentName, byte[] data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tempRoot);

        DeleteOldOpenFolders(tempRoot, DateTime.UtcNow - s_openFolderMaxAge);

        var targetDir = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        return WriteToDirectory(targetDir, attachmentName, data);
    }

    /// <summary>
    /// Deletes the per-open subfolders of <paramref name="tempRoot"/> last written before
    /// <paramref name="olderThanUtc"/>. Only folders created by <see cref="WriteForOpening"/>
    /// (GUID names) are touched; folders that cannot be deleted are skipped.
    /// </summary>
    public static void DeleteOldOpenFolders(string tempRoot, DateTime olderThanUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tempRoot);

        if (!Directory.Exists(tempRoot))
            return;

        foreach (var dir in Directory.EnumerateDirectories(tempRoot))
        {
            if (!Guid.TryParseExact(Path.GetFileName(dir), "N", out _) ||
                Directory.GetLastWriteTimeUtc(dir) >= olderThanUtc)
            {
                continue;
            }

            try
            {
                Directory.Delete(dir, recursive: true);
            }
            // The attachment may still be open in its viewer; it is retried on the next open.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// Writes an attachment into <paramref name="directory"/> under its sanitized name,
    /// appending " (n)" if a file with that name already exists.
    /// </summary>
    public static string WriteToDirectory(string directory, string? attachmentName, byte[] data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(data);

        var fullDirectory = Path.GetFullPath(directory);
        Directory.CreateDirectory(fullDirectory);

        var fileName = SanitizeFileName(attachmentName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);

        for (var counter = 0; ; counter++)
        {
            var candidate = counter == 0 ? fileName : $"{stem} ({counter}){extension}";
            var targetPath = EnsureInsideDirectory(fullDirectory, Path.Combine(fullDirectory, candidate));

            try
            {
                using var stream = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write);
                stream.Write(data);
                return targetPath;
            }
            catch (IOException) when (File.Exists(targetPath))
            {
            }
        }
    }

    private static string EnsureInsideDirectory(string fullDirectory, string path)
    {
        var fullPath = Path.GetFullPath(path);

        if (!string.Equals(
                Path.GetDirectoryName(fullPath),
                Path.TrimEndingDirectorySeparator(fullDirectory),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Target path \"{fullPath}\" is outside of \"{fullDirectory}\".");
        }

        return fullPath;
    }

    private static bool IsInvalidFileNameChar(char c) =>
        c < 32 || c == 127
        || c is '"' or '<' or '>' or '|' or ':' or '*' or '?' or '\\' or '/'
        // Format characters such as U+202E (right-to-left override) can disguise the real extension.
        || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format;

    private static string LimitLength(string name)
    {
        if (name.Length <= MaxFileNameLength)
            return name;

        var extension = Path.GetExtension(name);
        if (extension.Length > MaxExtensionLength)
            extension = string.Empty;

        var stemLength = MaxFileNameLength - extension.Length;
        if (char.IsHighSurrogate(name[stemLength - 1]))
            stemLength--;

        return name[..stemLength].TrimEnd(' ', '.') + extension;
    }
}
