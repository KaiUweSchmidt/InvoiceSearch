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
    private Func<EmailAccount, FakeSearch>? _searchFor;
    private Func<InvoiceAnalysis?> _analyze = () => new InvoiceAnalysis(true, 1m, "2026-01-15", "Stadtwerke");

    private string ExportDirectory => Path.Combine(TempDirectory, "export");

    private Task<ExitCode> RunAsync(CommandLineOptions options, string? savedExportPath = null, CancellationToken cancellationToken = default) =>
        new HeadlessRunner(
            Accounts, Cache, Rules, new FakeClassifier(() => _analyze()),
            account => new FakeSession(["INBOX"], () => _searchFor?.Invoke(account) ?? _search),
            savedExportPath, new RunLog(Path.Combine(TempDirectory, "logs"), _console)).RunAsync(options, cancellationToken);

    private int ExportedFiles => Directory.Exists(ExportDirectory)
        ? Directory.GetFiles(ExportDirectory, "*", SearchOption.AllDirectories).Length
        : 0;

    [Fact]
    public async Task WhenInvoiceDateIsImplausibleThenSearchAndExportLogItAndExportToReviewDirectory()
    {
        _search = new FakeSearch(Document(AddAccount().Id, 1) with { InvoiceDate = "2026-09-01", InvoiceIssuer = "Stadtwerke" });

        Assert.Equal(ExitCode.Success, await RunAsync(SearchAndExport, ExportDirectory));

        var output = _console.ToString();
        Assert.Contains("Rechnungsdatum unplausibel: Aussteller \"Stadtwerke\", Rechnungsdatum 2026-09-01, Mail-Eingang 2026-01-20, Datei \"rechnung.pdf\"", output);
        Assert.Contains("exportiert nach \"Zu prüfen\": Aussteller \"Stadtwerke\"", output);
        Assert.Contains("1 wegen unplausiblem Rechnungsdatum", output);
        Assert.Single(Directory.GetFiles(Path.Combine(ExportDirectory, AttachmentFileService.ReviewDirectory)));
    }

    [Fact]
    public async Task WhenInvoiceDateIsPlausibleThenNothingIsLoggedAsImplausible()
    {
        _search = new FakeSearch(Document(AddAccount().Id, 1));

        await RunAsync(SearchAndExport, ExportDirectory);

        Assert.DoesNotContain("Rechnungsdatum unplausibel", _console.ToString());
        Assert.Contains("0 wegen unplausiblem Rechnungsdatum", _console.ToString());
    }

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
    public async Task WhenOneOfTwoAccountsFailsThenOthersAreExportedWithPartialFailure()
    {
        var broken = AddAccount("Defekt");
        var working = AddAccount("Gut");
        _searchFor = account => account.Id == broken.Id
            ? new FakeSearch { Failure = new OutlookUnavailableException("Outlook fehlt") }
            : new FakeSearch(Document(working.Id, 1));

        Assert.Equal(ExitCode.PartialFailure, await RunAsync(SearchAndExport, ExportDirectory));
        Assert.Equal(1, ExportedFiles);
        Assert.Contains("Konto nicht durchsucht: Defekt: Outlook fehlt", _console.ToString());
    }

    [Fact]
    public async Task WhenClassifierFailsThenRemainingAccountsAreNotSearched()
    {
        AddAccount("A");
        AddAccount("B");
        var searched = 0;
        _searchFor = _ =>
        {
            searched++;
            return new FakeSearch { Failure = new ClassifierUnavailableException(new HttpRequestException("Connection refused")) };
        };

        Assert.Equal(ExitCode.Aborted, await RunAsync(SearchAndExport, ExportDirectory));
        Assert.Equal(1, searched);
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
