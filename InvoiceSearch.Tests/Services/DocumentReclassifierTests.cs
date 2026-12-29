using System.Net.Http;
using System.Text;
using InvoiceSearch.Data;
using InvoiceSearch.Models;
using InvoiceSearch.Services;
using Microsoft.Data.Sqlite;

namespace InvoiceSearch.Tests.Services;

public class DocumentReclassifierTests : IDisposable
{
    private sealed class FakeClassifier(Func<ClassificationInput, InvoiceAnalysis?> analyze) : IInvoiceClassifier
    {
        public List<ClassificationInput> Inputs { get; } = [];

        public Task<InvoiceAnalysis?> AnalyzeDocumentAsync(
            ClassificationInput input, IReadOnlyList<ClassificationRule>? customRules, CancellationToken cancellationToken)
        {
            Inputs.Add(input);
            return Task.FromResult(analyze(input));
        }
    }

    private readonly SqliteConnection _connection;
    private readonly DocumentCacheRepository _cache;

    public DocumentReclassifierTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE EmailAccounts (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                DisplayName TEXT NOT NULL,
                EmailAddress TEXT NOT NULL,
                ImapServer TEXT NOT NULL,
                ImapPort INTEGER NOT NULL DEFAULT 993,
                UseSsl INTEGER NOT NULL DEFAULT 1,
                Username TEXT NOT NULL,
                EncryptedPassword BLOB NOT NULL
            );
            INSERT INTO EmailAccounts (Id, DisplayName, EmailAddress, ImapServer, Username, EncryptedPassword)
            VALUES (1, 'Test', 'test@example.com', 'imap.example.com', 'user', X'01');
            """;
        cmd.ExecuteNonQuery();

        _cache = new DocumentCacheRepository(_connection);
    }

    public void Dispose()
    {
        _cache.Dispose();
        _connection.Dispose();
    }

    private InvoiceSearchResult Store(
        string text, bool classifiedManually = false, string folder = "INBOX", byte[]? data = null, string name = "rechnung.pdf")
    {
        var document = new CachedDocument
        {
            AccountId = 1,
            Folder = folder,
            Uid = 5,
            AttachmentName = name,
            DocumentText = text,
            AttachmentData = data ?? [],
            From = "Stadtwerke <info@example.com>",
            Subject = "Ihre Rechnung",
            ReceivedDate = new DateTime(2026, 1, 20),
            IsInvoice = false,
            ClassifiedManually = classifiedManually
        };
        _cache.SaveCachedDocument(document);
        return document.ToSearchResult();
    }

    private InvoiceSearchResult Stored(string folder = "INBOX")
        => _cache.GetAllCachedResults().Single(r => r.Folder == folder);

    [Fact]
    public async Task WhenClassifierMarksAmountUncertainThenMarkIsStoredAndReturned()
    {
        var document = Store("Rechnung 4711");
        var classifier = new FakeClassifier(_ => new InvoiceAnalysis(true, 123.45m, "2026-01-15", "Stadtwerke") { IsAmountUncertain = true });

        var result = await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.True(result.Updated!.IsAmountUncertain);
        Assert.True(Stored().IsAmountUncertain);
    }

    [Fact]
    public async Task WhenClassifierMarksIssuerAndNumberUncertainThenMarksAreStoredAndReturned()
    {
        var document = Store("Rechnung 4711");
        var classifier = new FakeClassifier(_ => new InvoiceAnalysis(true, 47.11m, "2026-01-15", "Erfunden AG", "X-99")
        {
            IsIssuerUncertain = true,
            IsInvoiceNumberUncertain = true
        });

        var result = await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.True(result.Updated!.IsIssuerUncertain);
        Assert.True(result.Updated.IsInvoiceNumberUncertain);
        Assert.True(Stored().IsIssuerUncertain);
        Assert.True(Stored().IsInvoiceNumberUncertain);
    }

    [Fact]
    public async Task WhenClassifierAnswersThenFieldsAreStoredAndReturned()
    {
        var document = Store("Rechnung 4711");
        var classifier = new FakeClassifier(_ => new InvoiceAnalysis(true, 99.5m, "2026-01-15", "Stadtwerke", "SW-2026-1") { MatchedRule = "Strom" });

        var result = await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.Equal(DocumentReclassifier.Outcome.Updated, result.Outcome);
        Assert.True(result.Updated!.IsInvoice);
        Assert.Equal(99.5m, result.Updated.InvoiceAmount);
        Assert.Equal("SW-2026-1", result.Updated.InvoiceNumber);
        var stored = Stored();
        Assert.True(stored.IsInvoice);
        Assert.Equal(99.5m, stored.InvoiceAmount);
        Assert.Equal("2026-01-15", stored.InvoiceDate);
        Assert.Equal("Stadtwerke", stored.InvoiceIssuer);
        Assert.Equal("Strom", stored.MatchedRule);
        Assert.Equal("SW-2026-1", stored.InvoiceNumber);
    }

    private sealed class UnreachableOllamaHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("Connection refused");
    }

    [Fact]
    public async Task WhenCachedTextIsEInvoiceThenReclassificationStoresItsFieldsWithoutOllama()
    {
        var document = Store(EInvoiceReaderTests.CiiInvoice);
        var classifier = new ClassificationService(new HttpClient(new UnreachableOllamaHandler()));

        var result = await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.Equal(DocumentReclassifier.Outcome.Updated, result.Outcome);
        var stored = Stored();
        Assert.True(stored.IsInvoice);
        Assert.Equal(1234.49m, stored.InvoiceAmount);
        Assert.Equal("2026-12-05", stored.InvoiceDate);
        Assert.Equal("Beispiel Bürobedarf AG", stored.InvoiceIssuer);
        Assert.Equal(EInvoiceReader.MatchedRuleName, stored.MatchedRule);
        Assert.Equal("2026-4711", stored.InvoiceNumber);
    }

    [Fact]
    public async Task WhenCachedPdfEmbedsFacturXThenReclassificationReadsXmlFromStoredAttachment()
    {
        var pdf = EmbeddedFilePdf.Create("Rechnung 2026-4711", "factur-x.xml", Encoding.UTF8.GetBytes(EInvoiceReaderTests.CiiInvoice));
        var document = Store("Rechnung 2026-4711", data: pdf);
        var classifier = new ClassificationService(new HttpClient(new UnreachableOllamaHandler()));

        var result = await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.Equal(DocumentReclassifier.Outcome.Updated, result.Outcome);
        var stored = Stored();
        Assert.True(stored.IsInvoice);
        Assert.Equal(1234.49m, stored.InvoiceAmount);
        Assert.Equal("2026-4711", stored.InvoiceNumber);
        Assert.Equal(EInvoiceReader.MatchedRuleName, stored.MatchedRule);
    }

    [Fact]
    public async Task WhenCachedPdfWithoutTextEmbedsEInvoiceThenItIsReclassifiedInsteadOfNoText()
    {
        var pdf = EmbeddedFilePdf.Create("", "xrechnung.xml", Encoding.UTF8.GetBytes(EInvoiceReaderTests.UblInvoice));
        var document = Store("", data: pdf);
        var classifier = new ClassificationService(new HttpClient(new UnreachableOllamaHandler()));

        var result = await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.Equal(DocumentReclassifier.Outcome.Updated, result.Outcome);
        Assert.Equal(399.80m, Stored().InvoiceAmount);
    }

    [Fact]
    public async Task WhenCachedNonPdfHasPdfBytesThenEmbeddedFilesAreIgnored()
    {
        var pdf = EmbeddedFilePdf.Create("", "factur-x.xml", Encoding.UTF8.GetBytes(EInvoiceReaderTests.UblInvoice));
        var document = Store("Rechnung", data: pdf, name: "rechnung.txt");
        var classifier = new FakeClassifier(_ => new InvoiceAnalysis(false, null, null, null));

        await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.Null(Assert.Single(classifier.Inputs).EmbeddedEInvoice);
    }

    [Fact]
    public async Task WhenCachedDocumentHasNoNumberYetThenReclassificationFillsIt()
    {
        var document = Store(EInvoiceReaderTests.UblInvoice);
        Assert.Null(Stored().InvoiceNumber);
        var classifier = new ClassificationService(new HttpClient(new UnreachableOllamaHandler()));

        var result = await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.Equal("RE-2026-0815", result.Updated!.InvoiceNumber);
        Assert.Equal("RE-2026-0815", Stored().InvoiceNumber);
    }

    [Fact]
    public async Task WhenClassifierFindsNoNumberAnymoreThenStoredNumberIsCleared()
    {
        _cache.SaveCachedDocument(new CachedDocument
        {
            AccountId = 1, Uid = 5, AttachmentName = "rechnung.pdf", DocumentText = "Rechnung", InvoiceNumber = "ALT-1"
        });
        var classifier = new FakeClassifier(_ => new InvoiceAnalysis(false, null, null, null));

        await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(Stored(), [], default);

        Assert.Null(Stored().InvoiceNumber);
    }

    [Fact]
    public async Task WhenDocumentIsClassifiedAgainThenClassifierGetsStoredTextAndMetadata()
    {
        var document = Store("Rechnung 4711");
        var classifier = new FakeClassifier(_ => new InvoiceAnalysis(false, null, null, null));

        await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        var input = Assert.Single(classifier.Inputs);
        Assert.Equal("Rechnung 4711", input.DocumentText);
        Assert.Equal("Stadtwerke <info@example.com>", input.From);
        Assert.Equal("Ihre Rechnung", input.Subject);
        Assert.Equal("rechnung.pdf", input.AttachmentName);
        Assert.Equal(new DateTime(2026, 1, 20), input.ReceivedDate);
    }

    [Fact]
    public async Task WhenDocumentIsClassifiedManuallyThenItIsSkippedWithoutClassifierCall()
    {
        var document = Store("Rechnung 4711", classifiedManually: true);
        var classifier = new FakeClassifier(_ => new InvoiceAnalysis(true, 1m, null, null));

        var result = await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.Equal(DocumentReclassifier.Outcome.SkippedManual, result.Outcome);
        Assert.Empty(classifier.Inputs);
        Assert.False(Stored().IsInvoice);
    }

    [Fact]
    public async Task WhenCachedTextIsBlankThenOutcomeIsNoTextWithoutClassifierCall()
    {
        var document = Store("  ");
        var classifier = new FakeClassifier(_ => new InvoiceAnalysis(true, 1m, null, null));

        var result = await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.Equal(DocumentReclassifier.Outcome.NoText, result.Outcome);
        Assert.Empty(classifier.Inputs);
    }

    [Fact]
    public async Task WhenClassifierAnswerIsUnusableThenStoredClassificationIsKept()
    {
        var document = Store("Rechnung 4711");
        var classifier = new FakeClassifier(_ => null);

        var result = await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.Equal(DocumentReclassifier.Outcome.Unchecked, result.Outcome);
        Assert.Null(result.Updated);
        Assert.False(Stored().IsInvoice);
    }

    [Fact]
    public async Task WhenClassifierIsUnreachableThenClassifierUnavailableExceptionIsThrown()
    {
        var document = Store("Rechnung 4711");
        var classifier = new FakeClassifier(_ => throw new HttpRequestException("Connection refused"));

        await Assert.ThrowsAsync<ClassifierUnavailableException>(
            () => new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default));
    }

    [Fact]
    public async Task WhenCachedPdfTextEndsAtNullCharacterThenFullTextIsClassifiedAndStored()
    {
        var pdf = EmbeddedFilePdf.Create(@"Rechnung RE\0002026 Betrag 123,45 EUR", "anhang.txt", "Anhang"u8.ToArray());
        var document = Store("Rechnung RE", data: pdf);
        var classifier = new FakeClassifier(_ => new InvoiceAnalysis(true, 123.45m, null, null));

        await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.Contains("Rechnung RE 2026 Betrag 123,45 EUR", Assert.Single(classifier.Inputs).DocumentText);
        Assert.Contains("Rechnung RE 2026 Betrag 123,45 EUR", _cache.GetDocumentText(1, "INBOX", 5, "rechnung.pdf"));
    }

    [Fact]
    public async Task WhenCachedPdfIsBrokenThenCachedTextIsClassifiedAndKept()
    {
        var document = Store("Rechnung 4711", data: "kein PDF"u8.ToArray());
        var classifier = new FakeClassifier(_ => new InvoiceAnalysis(false, null, null, null));

        await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.Equal("Rechnung 4711", Assert.Single(classifier.Inputs).DocumentText);
        Assert.Equal("Rechnung 4711", _cache.GetDocumentText(1, "INBOX", 5, "rechnung.pdf"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenCachedTextAttachmentIsUtf16WithoutBomThenTextIsRepaired(bool bigEndian)
    {
        var data = (bigEndian ? Encoding.BigEndianUnicode : Encoding.Unicode).GetBytes("Rechnung über 5 €");
        var document = Store("R e c h n u n g", data: data, name: "rechnung.txt");
        var classifier = new FakeClassifier(_ => new InvoiceAnalysis(true, 5m, null, null));

        await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.Equal("Rechnung über 5 €", Assert.Single(classifier.Inputs).DocumentText);
        Assert.Equal("Rechnung über 5 €", _cache.GetDocumentText(1, "INBOX", 5, "rechnung.txt"));
    }

    [Fact]
    public async Task WhenCachedTextAttachmentIsNoUtf16ThenCachedTextIsKept()
    {
        var document = Store("Gespeicherter Text", data: Encoding.UTF8.GetBytes("Anderer Text"), name: "rechnung.txt");
        var classifier = new FakeClassifier(_ => new InvoiceAnalysis(false, null, null, null));

        await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(document, [], default);

        Assert.Equal("Gespeicherter Text", Assert.Single(classifier.Inputs).DocumentText);
        Assert.Equal("Gespeicherter Text", _cache.GetDocumentText(1, "INBOX", 5, "rechnung.txt"));
    }

    [Fact]
    public async Task WhenDocumentLivesInOtherFolderThenItsTextAndRowAreUsed()
    {
        Store("Text im Posteingang");
        var archived = Store("Text im Archiv", folder: "Archiv");
        var classifier = new FakeClassifier(_ => new InvoiceAnalysis(true, 7m, null, null));

        await new DocumentReclassifier(classifier, _cache).ReclassifyAsync(archived, [], default);

        Assert.Equal("Text im Archiv", Assert.Single(classifier.Inputs).DocumentText);
        Assert.True(Stored("Archiv").IsInvoice);
        Assert.False(Stored("INBOX").IsInvoice);
    }
}