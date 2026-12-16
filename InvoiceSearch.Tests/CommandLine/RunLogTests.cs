using System.IO;
using InvoiceSearch.CommandLine;

namespace InvoiceSearch.Tests.CommandLine;

public sealed class RunLogTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "InvoiceSearchTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void WhenMessageIsWrittenThenConsoleAndUtf8FileContainIt()
    {
        var console = new StringWriter();

        new RunLog(_directory, console).Write("Prüfe Anhänge");
        new RunLog(_directory, console).Write("Fertig");

        var bytes = File.ReadAllBytes(Assert.Single(Directory.GetFiles(_directory)));
        Assert.NotEqual(0xEF, bytes[0]);
        var lines = System.Text.Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.EndsWith("Prüfe Anhänge", lines[0]);
        Assert.Equal(2, console.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public void WhenLogFileIsLockedThenRunContinuesWithConsoleOutput()
    {
        var console = new StringWriter();
        var log = new RunLog(_directory, console);
        log.Write("eins");
        using var blocked = new FileStream(Directory.GetFiles(_directory)[0], FileMode.Open, FileAccess.Read, FileShare.None);

        log.Write("zwei");

        Assert.Contains("zwei", console.ToString());
    }

    [Theory]
    [InlineData("a\r\n2026-01-01 gefälscht", "a 2026-01-01 gefälscht")]
    [InlineData("\u001b[31mrot", "_[31mrot")]
    [InlineData("rechnung\u202Efdp.exe", "rechnung_fdp.exe")]
    [InlineData("Müller & Söhne – €", "Müller & Söhne – €")]
    public void WhenTextHasControlCharactersThenTheyAreReplaced(string message, string expected)
    {
        Assert.Equal(expected, RunLog.Sanitize(message));
    }
}
