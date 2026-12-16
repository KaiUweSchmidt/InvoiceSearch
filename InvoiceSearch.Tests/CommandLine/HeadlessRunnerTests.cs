using System.IO;
using System.Net.Http;
using InvoiceSearch.CommandLine;
using InvoiceSearch.Models;
using InvoiceSearch.Services;
using MailKit;

namespace InvoiceSearch.Tests.CommandLine;

public class HeadlessRunnerTests : WorkflowFixture
{
    private static readonly CommandLineOptions SearchAndExport = new() { Search = true, Export = true };

    private readonly StringWriter _console = new();
    private FakeSearch _search = new();
    private Func<InvoiceAnalysis?> _analyze = () => new InvoiceAnalysis(true, 1m, "2026-01-15", "Stadtwerke");

    private string ExportDirectory => Path.Combine(TempDirectory, "export");

    private Task<ExitCode> RunAsync(CommandLineOptions options, string? savedExportPath = null, CancellationToken cancellationToken = default) =>
        new HeadlessRunner(
            Accounts, Cache, Rules, new FakeClassifier(() => _analyze()),
            _ => new FakeSession(["INBOX"], () => _search),
            savedExportPath, new RunLog(Path.Combine(TempDirectory, "logs"), _console)).RunAsync(options, cancellationToken);

    private int ExportedFiles => Directory.Exists(ExportDirectory)
        ? Directory.GetFiles(ExportDirectory, "*", SearchOption.AllDirectories).Length
        : 0;

    [Fact]
    public async Task WhenSearchAndExportSucceedThenNewInvoiceIsExported()
    {
        _search = new FakeSearch(Document(AddAccount().Id, 1)) { LastProcessedUid = 1 };

        Assert.Equal(ExitCode.Success, await RunAsync(SearchAndExport, ExportDirectory));
        Assert.Equal(1, ExportedFiles);
    }

    [Fact]
    public async Task WhenAllStepsRunThenExportUsesTheNewClassification()
    {
        _search = new FakeSearch(Document(AddAccount().Id, 1));
        _analyze = () => new InvoiceAnalysis(false, null, null, null);

        Assert.Equal(ExitCode.Success, await RunAsync(SearchAndExport with { Reclassify = true }, ExportDirectory));
        Assert.Equal(0, ExportedFiles);
    }

    [Fact]
    public async Task WhenExportPathIsGivenThenItOverridesTheSavedOne()
    {
        Cache.SaveCachedDocument(Document(AddAccount().Id, 1));

        await RunAsync(new CommandLineOptions { Export = true, ExportPath = ExportDirectory }, Path.Combine(TempDirectory, "anders"));

        Assert.Equal(1, ExportedFiles);
    }

    [Fact]
    public async Task WhenAttachmentWasNotCheckedThenExitCodeIsPartialFailure()
    {
        AddAccount();
        _search = new FakeSearch { UncheckedAttachments = 1 };

        Assert.Equal(ExitCode.PartialFailure, await RunAsync(SearchAndExport, ExportDirectory));
    }

    [Fact]
    public async Task WhenFolderIsMissingThenExitCodeIsPartialFailureAndFolderIsLogged()
    {
        AddAccount();
        _search = new FakeSearch { Failure = new FolderNotFoundException("INBOX") };

        Assert.Equal(ExitCode.PartialFailure, await RunAsync(new CommandLineOptions { Search = true }));
        Assert.Contains("Ordner nicht gefunden: Test: INBOX", _console.ToString());
    }

    [Fact]
    public async Task WhenPdfHasNoTextThenExitCodeIsSuccess()
    {
        AddAccount();
        _search = new FakeSearch { PdfsWithoutText = 2 };

        Assert.Equal(ExitCode.Success, await RunAsync(new CommandLineOptions { Search = true }));
    }

    [Fact]
    public async Task WhenExportFailsThenExitCodeIsPartialFailure()
    {
        Cache.SaveCachedDocument(Document(AddAccount().Id, 1));
        Directory.CreateDirectory(TempDirectory);
        File.WriteAllText(ExportDirectory, "");

        Assert.Equal(ExitCode.PartialFailure, await RunAsync(new CommandLineOptions { Export = true }, ExportDirectory));
    }

    [Fact]
    public async Task WhenNoExportPathIsKnownThenRunAbortsBeforeTheSearch()
    {
        _search = new FakeSearch(Document(AddAccount().Id, 1));

        Assert.Equal(ExitCode.Aborted, await RunAsync(SearchAndExport));
        Assert.Empty(Cache.GetAllCachedResults());
    }

    [Fact]
    public async Task WhenNoAccountExistsThenRunAborts()
    {
        Assert.Equal(ExitCode.Aborted, await RunAsync(new CommandLineOptions { Search = true }));
        Assert.Contains("Keine E-Mail-Konten", _console.ToString());
    }

    public static TheoryData<Exception> AbortingFailures =>
    [
        new ClassifierUnavailableException(new HttpRequestException("Connection refused")),
        new OutlookUnavailableException("Outlook fehlt"),
        new InvalidOperationException("Sonstiges")
    ];

    [Theory]
    [MemberData(nameof(AbortingFailures), DisableDiscoveryEnumeration = true)]
    public async Task WhenSearchIsAbortedThenNothingIsExported(Exception failure)
    {
        _search = new FakeSearch(Document(AddAccount().Id, 1)) { Failure = failure };

        Assert.Equal(ExitCode.Aborted, await RunAsync(SearchAndExport, ExportDirectory));
        Assert.Equal(0, ExportedFiles);
        Assert.Contains("Abbruch", _console.ToString());
    }

    [Fact]
    public async Task WhenRunIsCancelledThenExitCodeIsAborted()
    {
        AddAccount();

        Assert.Equal(ExitCode.Aborted, await RunAsync(SearchAndExport, ExportDirectory, new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task WhenRunFinishesThenNoDocumentTextIsLogged()
    {
        _search = new FakeSearch(Document(AddAccount().Id, 1) with { DocumentText = "GEHEIMER INHALT" });

        await RunAsync(SearchAndExport with { Reclassify = true }, ExportDirectory);

        Assert.DoesNotContain("GEHEIM", _console.ToString());
    }
}
