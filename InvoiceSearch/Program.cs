using InvoiceSearch.CommandLine;

namespace InvoiceSearch;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0)
            return (int)HeadlessHost.Run(args);

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
