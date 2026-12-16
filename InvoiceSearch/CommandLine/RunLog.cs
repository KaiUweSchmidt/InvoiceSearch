using System.Globalization;
using System.IO;
using System.Text;

namespace InvoiceSearch.CommandLine;

/// <summary>
/// Writes the messages of a run to the console and to one log file per month.
/// </summary>
public sealed class RunLog(string directory, TextWriter console, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public static string DefaultDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InvoiceSearch", "logs");

    public void Write(string message)
    {
        var now = _time.GetLocalNow();
        var text = Sanitize(message);
        console.WriteLine(text);
        AppendToFile(
            Path.Combine(directory, now.ToString("yyyy-MM", CultureInfo.InvariantCulture) + ".log"),
            $"{now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} [{Environment.ProcessId}] {text}\n");
    }

    /// <summary>
    /// Attachment and folder names come from arbitrary senders: without this they could forge log lines or
    /// send escape sequences to the terminal.
    /// </summary>
    public static string Sanitize(string message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var sb = new StringBuilder(message.Length);
        foreach (var c in message.ReplaceLineEndings(" "))
        {
            var isUnsafe = char.IsControl(c)
                || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Format
                    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
            sb.Append(isUnsafe ? '_' : c);
        }

        return sb.ToString();
    }

    // A second run that finds the lock taken writes to the same file, so it is opened per line only. A log
    // that cannot be written must not stop the run; the message is still on the console.
    private static void AppendToFile(string path, string line)
    {
        const int attempts = 10;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path, line, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                return;
            }
            catch (IOException) when (attempt < attempts)
            {
                Thread.Sleep(20);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }
        }
    }
}
