using System.IO;

namespace InvoiceSearch.Services;

/// <summary>
/// Ensures that only one search, reclassification or export runs at a time, across windows and command
/// line runs. An exclusively opened file also works between the desktop and a scheduled task in another
/// Windows session, and the system releases it if the process dies.
/// </summary>
public sealed class RunLock : IDisposable
{
    public const string BusyMessage =
        "Es läuft bereits eine Suche, Neuklassifizierung oder ein Export (Fenster oder Kommandozeile).";

    private const int ErrorSharingViolation = unchecked((int)0x80070020);

    private readonly FileStream _stream;

    private RunLock(FileStream stream) => _stream = stream;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InvoiceSearch", "run.lock");

    /// <summary>
    /// Returns the lock, or <c>null</c> if another run holds it.
    /// </summary>
    public static RunLock? TryAcquire(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        try
        {
            return new RunLock(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException ex) when (ex.HResult == ErrorSharingViolation)
        {
            return null;
        }
    }

    public void Dispose() => _stream.Dispose();
}
