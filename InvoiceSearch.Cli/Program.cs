using InvoiceSearch.CommandLine;

namespace InvoiceSearch.Cli;

/// <summary>
/// Console counterpart of the app: a shell does not wait for a window program and gets neither its output
/// nor its exit code.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args) => (int)HeadlessHost.Run(args);
}
