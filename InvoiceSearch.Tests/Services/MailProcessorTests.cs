using System.IO;
using System.Net.Http;
using System.Text;
using InvoiceSearch.Models;
using InvoiceSearch.Services;
using MimeKit;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace InvoiceSearch.Tests.Services;

public class MailProcessorTests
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

    private static readonly InvoiceAnalysis s_invoice = new(true, 99.5m, "2026-01-15", "Stadtwerke");

    private static FakeClassifier ClassifierByText() => new(input =>
        input.DocumentText.Contains("offline") ? throw new HttpRequestException("Connection refused")
        : input.DocumentText.Contains("Rechnung") ? s_invoice
        : new InvoiceAnalysis(false, null, null, null) { MatchedRule = "Werbung" });

    private static AttachmentSource Text(string fileName, string content)
        => new(fileName, _ => Task.FromResult<MimePart?>(new TextPart("plain") { Text = content }));

    private static AttachmentSource Binary(string fileName, byte[] data)
        => new(fileName, _ => Task.FromResult<MimePart?>(new MimePart("application", "octet-stream")
        {
            Content = new MimeContent(new MemoryStream(data))
        }));

    private static MailToProcess Mail(uint uid, params AttachmentSource[] attachments)
        => new(uid, "Stadtwerke <info@example.com>", "Ihre Unterlagen", new DateTime(2026, 1, 20), attachments);

    private static async Task<List<CachedDocument>> CollectAsync(
        MailProcessor processor, IEnumerable<MailToProcess> mails, CancellationToken cancellationToken = default)
    {
        var documents = new List<CachedDocument>();
        await foreach (var document in processor.ProcessAsync(7, mails, cancellationToken: cancellationToken))
            documents.Add(document);
        return documents;
    }

    private static byte[] CreatePdf(string? text)
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(PageSize.A4);
        if (text is not null)
        {
            var font = builder.AddStandard14Font(Standard14Font.Helvetica);
            page.AddText(text, 12, new PdfPoint(50, 700), font);
        }

        return builder.Build();
    }

    [Fact]
    public async Task WhenEmailHasAttachmentsWithTheSameNameThenEachIsCachedUnderItsOwnName()
    {
        var processor = new MailProcessor(ClassifierByText(), rules: null);

        var documents = await CollectAsync(processor,
            [Mail(1, Text("Rechnung.txt", "Rechnung Nr. 1"), Text("Rechnung.txt", "Rechnung Nr. 2"), Text("Rechnung.txt", "Rechnung Nr. 3"))]);

        Assert.Equal(["Rechnung.txt", "Rechnung (2).txt", "Rechnung (3).txt"], documents.Select(d => d.AttachmentName));
        Assert.Equal(["Rechnung Nr. 1", "Rechnung Nr. 2", "Rechnung Nr. 3"], documents.Select(d => d.DocumentText));
    }

    [Fact]
    public async Task WhenAttachmentIsClassifiedThenClassifierGetsReceiptOfTheEmail()
    {
        var classifier = ClassifierByText();
        var processor = new MailProcessor(classifier, rules: null);

        await CollectAsync(processor, [Mail(1, Text("rechnung.txt", "Rechnung Nr. 1"))]);

        Assert.Equal(new DateTime(2026, 1, 20), Assert.Single(classifier.Inputs).ReceivedDate);
    }

    [Fact]
    public async Task WhenClassifierMarksAmountUncertainThenCachedDocumentKeepsTheMark()
    {
        var processor = new MailProcessor(new FakeClassifier(_ => s_invoice with { IsAmountUncertain = true }), rules: null);

        var documents = await CollectAsync(processor, [Mail(1, Text("rechnung.txt", "Rechnung Nr. 1"))]);

        Assert.True(Assert.Single(documents).IsAmountUncertain);
    }

    [Fact]
    public async Task WhenClassifierMarksIssuerAndNumberUncertainThenCachedDocumentKeepsTheMarks()
    {
        var processor = new MailProcessor(
            new FakeClassifier(_ => s_invoice with { IsIssuerUncertain = true, IsInvoiceNumberUncertain = true }), rules: null);

        var documents = await CollectAsync(processor, [Mail(1, Text("rechnung.txt", "Rechnung Nr. 1"))]);

        var document = Assert.Single(documents);
        Assert.True(document.IsIssuerUncertain);
        Assert.True(document.IsInvoiceNumberUncertain);
    }

    [Fact]
    public void WhenNumberedNameIsAlreadyTakenThenNextFreeNumberIsUsed()
    {
        var names = MailProcessor.WithUniqueNames(
            [Text("a.pdf", ""), Text("a.pdf", ""), Text("a (2).pdf", ""), Text("ohne", ""), Text("ohne", "")])
            .Select(a => a.FileName);

        Assert.Equal(["a.pdf", "a (3).pdf", "a (2).pdf", "ohne", "ohne (2)"], names);
    }

    [Fact]
    public async Task WhenAttachmentsAreClassifiedThenInvoicesAndNonInvoicesAreReturned()
    {
        var processor = new MailProcessor(ClassifierByText(), rules: null);

        var documents = await CollectAsync(processor,
            [Mail(1, Text("rechnung.txt", "Rechnung Nr. 1"), Text("werbung.txt", "Sonderangebot"))]);

        Assert.Equal(2, documents.Count);
        var invoice = documents[0];
        Assert.True(invoice.IsInvoice);
        Assert.Equal(7, invoice.AccountId);
        Assert.Equal(1u, invoice.Uid);
        Assert.Equal("rechnung.txt", invoice.AttachmentName);
        Assert.Equal("Rechnung Nr. 1", invoice.DocumentText);
        Assert.Equal(99.5m, invoice.InvoiceAmount);
        Assert.Equal("Stadtwerke", invoice.InvoiceIssuer);
        Assert.Equal("Ihre Unterlagen", invoice.Subject);
        Assert.NotEmpty(invoice.AttachmentData);

        var nonInvoice = documents[1];
        Assert.False(nonInvoice.IsInvoice);
        Assert.Equal("Werbung", nonInvoice.MatchedRule);
        Assert.Equal("Sonderangebot", nonInvoice.DocumentText);
        Assert.Equal(1u, processor.LastCompletedUid);
        Assert.Equal(0, processor.UncheckedAttachments);
    }

    [Fact]
    public async Task WhenClassifierThrowsHttpRequestExceptionThenProcessingAbortsAfterLastCompleteMail()
    {
        var processor = new MailProcessor(ClassifierByText(), rules: null);
        var documents = new List<CachedDocument>();
        MailToProcess[] mails =
        [
            Mail(1, Text("a.txt", "Rechnung A")),
            Mail(2, Text("b.txt", "Rechnung B"), Text("c.txt", "offline")),
            Mail(3, Text("d.txt", "Rechnung D"))
        ];

        var ex = await Assert.ThrowsAsync<ClassifierUnavailableException>(async () =>
        {
            await foreach (var document in processor.ProcessAsync(7, mails))
                documents.Add(document);
        });

        Assert.IsType<HttpRequestException>(ex.InnerException);
        Assert.Equal(1u, processor.LastCompletedUid);
        Assert.Equal(["a.txt"], documents.Select(d => d.AttachmentName));
    }

    [Fact]
    public async Task WhenClassifierTimesOutThenClassifierUnavailableExceptionIsThrown()
    {
        var classifier = new FakeClassifier(_ => throw new TaskCanceledException("Timeout"));
        var processor = new MailProcessor(classifier, rules: null);

        await Assert.ThrowsAsync<ClassifierUnavailableException>(
            () => CollectAsync(processor, [Mail(5, Text("a.txt", "Rechnung"))]));

        Assert.Null(processor.LastCompletedUid);
    }

    [Fact]
    public async Task WhenUserCancelsThenOperationCanceledExceptionIsThrown()
    {
        using var cts = new CancellationTokenSource();
        var classifier = new FakeClassifier(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        var processor = new MailProcessor(classifier, rules: null);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CollectAsync(processor, [Mail(5, Text("a.txt", "Rechnung"))], cts.Token));

        Assert.Null(processor.LastCompletedUid);
    }

    [Fact]
    public async Task WhenPdfIsBrokenThenItIsCachedAsUncheckedNonInvoiceAndProcessingContinues()
    {
        var classifier = ClassifierByText();
        var processor = new MailProcessor(classifier, rules: null);
        var brokenPdf = Encoding.ASCII.GetBytes("%PDF-1.7 kaputt");

        var documents = await CollectAsync(processor,
            [Mail(1, Binary("kaputt.pdf", brokenPdf)), Mail(2, Text("b.txt", "Rechnung B"))]);

        Assert.Equal(2, documents.Count);
        Assert.False(documents[0].IsInvoice);
        Assert.Equal(brokenPdf, documents[0].AttachmentData);
        Assert.True(documents[1].IsInvoice);
        Assert.Equal(1, processor.UncheckedAttachments);
        Assert.Equal(2u, processor.LastCompletedUid);
        Assert.Single(classifier.Inputs);
    }

    [Fact]
    public async Task WhenClassifierAnswerIsUnusableThenDocumentIsCachedAsNonInvoiceAndCountedUnchecked()
    {
        var processor = new MailProcessor(new FakeClassifier(_ => null), rules: null);

        var documents = await CollectAsync(processor, [Mail(1, Text("a.txt", "Rechnung"))]);

        var document = Assert.Single(documents);
        Assert.False(document.IsInvoice);
        Assert.Equal("Rechnung", document.DocumentText);
        Assert.Equal(1, processor.UncheckedAttachments);
        Assert.Equal(1u, processor.LastCompletedUid);
    }

    [Fact]
    public async Task WhenAttachmentHasNoContentThenItIsCountedUnchecked()
    {
        var processor = new MailProcessor(ClassifierByText(), rules: null);
        var empty = new AttachmentSource("leer.pdf", _ => Task.FromResult<MimePart?>(null));

        var documents = await CollectAsync(processor, [Mail(1, empty)]);

        Assert.False(Assert.Single(documents).IsInvoice);
        Assert.Equal(1, processor.UncheckedAttachments);
        Assert.Equal(1u, processor.LastCompletedUid);
    }

    [Fact]
    public async Task WhenPdfHasNoTextThenItIsCachedAndCountedWithoutAskingClassifier()
    {
        var classifier = ClassifierByText();
        var processor = new MailProcessor(classifier, rules: null);
        var scan = CreatePdf(text: null);

        var documents = await CollectAsync(processor, [Mail(1, Binary("scan.pdf", scan))]);

        var document = Assert.Single(documents);
        Assert.False(document.IsInvoice);
        Assert.Equal(scan, document.AttachmentData);
        Assert.Equal(1, processor.PdfsWithoutText);
        Assert.Equal(0, processor.UncheckedAttachments);
        Assert.Empty(classifier.Inputs);
    }

    [Fact]
    public async Task WhenPdfHasTextThenItsTextIsClassified()
    {
        var classifier = ClassifierByText();
        var processor = new MailProcessor(classifier, rules: null);

        var documents = await CollectAsync(processor, [Mail(1, Binary("rechnung.PDF", CreatePdf("Rechnung 2026-17")))]);

        Assert.True(Assert.Single(documents).IsInvoice);
        Assert.Contains("Rechnung 2026-17", Assert.Single(classifier.Inputs).DocumentText);
    }

    [Fact]
    public async Task WhenTextAttachmentIsLatin1ThenUmlautsReachClassifier()
    {
        var classifier = ClassifierByText();
        var processor = new MailProcessor(classifier, rules: null);
        var part = new TextPart("plain") { Content = new MimeContent(new MemoryStream(Encoding.Latin1.GetBytes("Rechnung für Größe Ä"))) };
        part.ContentType.Charset = "iso-8859-1";

        var documents = await CollectAsync(processor,
            [Mail(1, new AttachmentSource("rechnung.txt", _ => Task.FromResult<MimePart?>(part)))]);

        Assert.Equal("Rechnung für Größe Ä", Assert.Single(classifier.Inputs).DocumentText);
        Assert.Equal("Rechnung für Größe Ä", Assert.Single(documents).DocumentText);
    }

    [Fact]
    public async Task WhenMailHasNoAttachmentsThenItCountsAsCompleted()
    {
        var processor = new MailProcessor(ClassifierByText(), rules: null);

        var documents = await CollectAsync(processor, [Mail(4), Mail(9)]);

        Assert.Empty(documents);
        Assert.Equal(9u, processor.LastCompletedUid);
        Assert.Equal(0, processor.MailsWithAttachments);
    }

    [Fact]
    public async Task WhenMailsAreUnorderedThenTheyAreProcessedInUidOrder()
    {
        var processor = new MailProcessor(ClassifierByText(), rules: null);

        await Assert.ThrowsAsync<ClassifierUnavailableException>(() => CollectAsync(processor,
            [Mail(3, Text("c.txt", "Rechnung C")), Mail(1, Text("a.txt", "offline"))]));

        Assert.Null(processor.LastCompletedUid);
    }

    private sealed class UnreachableOllamaHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new HttpRequestException("Connection refused");
    }

    [Fact]
    public async Task WhenXmlAttachmentIsEInvoiceThenItIsCachedAsInvoiceWithoutOllama()
    {
        var classifier = new ClassificationService(new HttpClient(new UnreachableOllamaHandler()));
        var processor = new MailProcessor(classifier, rules: null);
        byte[] data = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(EInvoiceReaderTests.UblInvoice)];

        var document = Assert.Single(await CollectAsync(processor, [Mail(1, Binary("xrechnung.xml", data))]));

        Assert.True(document.IsInvoice);
        Assert.Equal(399.80m, document.InvoiceAmount);
        Assert.Equal("2026-11-03", document.InvoiceDate);
        Assert.Equal("Muster Haustechnik GmbH & Co. KG", document.InvoiceIssuer);
        Assert.Equal(EInvoiceReader.MatchedRuleName, document.MatchedRule);
        Assert.Equal("RE-2026-0815", document.InvoiceNumber);
        Assert.Equal(0, processor.UncheckedAttachments);
    }

    [Fact]
    public async Task WhenXmlAttachmentIsMicrosoftXRechnungThenItIsCachedAsInvoiceWithoutOllama()
    {
        var classifier = new ClassificationService(new HttpClient(new UnreachableOllamaHandler()));
        var processor = new MailProcessor(classifier, rules: null);
        var data = Encoding.UTF8.GetBytes(EInvoiceReaderTests.MicrosoftInvoice);

        var document = Assert.Single(await CollectAsync(processor,
            [Mail(1, Binary("Microsoft_Deutschland_GmbH_DE-TI2600000042.xml", data))]));

        Assert.True(document.IsInvoice);
        Assert.Equal(15.16m, document.InvoiceAmount);
        Assert.Equal("2026-12-20", document.InvoiceDate);
        Assert.Equal("DE-TI2600000042", document.InvoiceNumber);
        Assert.Equal(EInvoiceReader.MatchedRuleName, document.MatchedRule);
    }

    private static async Task<List<string>> MessagesAsync(MailProcessor processor, params MailToProcess[] mails)
    {
        var messages = new List<string>();
        await foreach (var _ in processor.ProcessAsync(7, mails, new SynchronousProgress(messages.Add)))
        {
        }

        return messages;
    }

    [Fact]
    public async Task WhenModelRejectsAttachmentThenTheReasonIsReported()
    {
        var processor = new MailProcessor(new FakeClassifier(_ => new InvoiceAnalysis(false, null, null, null)), rules: null);

        var messages = await MessagesAsync(processor, Mail(1, Text("info.txt", "Newsletter")));

        Assert.Contains("Anhang \"info.txt\" ist keine Rechnung laut Modell.", messages);
    }

    [Fact]
    public async Task WhenExcludeRuleRejectsAttachmentThenTheRuleIsReported()
    {
        var rules = new List<ClassificationRule> { new() { Name = "Werbung", Pattern = "Newsletter" } };
        var processor = new MailProcessor(ClassifierByText(), rules);

        var messages = await MessagesAsync(processor, Mail(1, Text("info.txt", "Newsletter")));

        Assert.Contains("Anhang \"info.txt\" ist keine Rechnung laut Regel \"Werbung\".", messages);
    }

    [Fact]
    public async Task WhenModelRejectsWithHintThenTheHintIsReported()
    {
        var processor = new MailProcessor(
            new FakeClassifier(_ => new InvoiceAnalysis(false, null, null, null) { MatchedRule = "Ähnlich wie \"a.pdf\" (manuell, 92 %)" }),
            rules: null);

        var messages = await MessagesAsync(processor, Mail(1, Text("info.txt", "Newsletter")));

        Assert.Contains("Anhang \"info.txt\" ist keine Rechnung laut Modell (Ähnlich wie \"a.pdf\" (manuell, 92 %)).", messages);
    }

    [Fact]
    public async Task WhenAttachmentIsInvoiceThenNoRejectionIsReported()
    {
        var processor = new MailProcessor(ClassifierByText(), rules: null);

        var messages = await MessagesAsync(processor, Mail(1, Text("rechnung.txt", "Rechnung Nr. 1")));

        Assert.DoesNotContain(messages, m => m.Contains("keine Rechnung"));
    }

    [Fact]
    public async Task WhenAttachmentIsNotCheckedThenTheReasonIsReported()
    {
        var processor = new MailProcessor(new FakeClassifier(_ => null), rules: null);

        var messages = await MessagesAsync(processor,
            Mail(1, Text("a.txt", "Rechnung")),
            Mail(2, new AttachmentSource("leer.pdf", _ => Task.FromResult<MimePart?>(null))),
            Mail(3, Binary("kaputt.pdf", Encoding.ASCII.GetBytes("%PDF-1.7 kaputt"))),
            Mail(4, Binary("scan.pdf", CreatePdf(text: null))));

        Assert.Contains($"Anhang \"a.txt\" wird nicht geprüft: {MailProcessor.NoAnswerReason}.", messages);
        Assert.Contains("Anhang \"leer.pdf\" hat keinen Inhalt und wird nicht geprüft.", messages);
        Assert.Contains("Anhang \"kaputt.pdf\" ist nicht lesbar und wird nicht geprüft.", messages);
        Assert.Contains("Anhang \"scan.pdf\" ist ein PDF ohne Text und wird übersprungen.", messages);
    }

    [Fact]
    public async Task WhenPdfEmbedsFacturXThenItIsCachedAsInvoiceWithoutOllama()
    {
        var classifier = new ClassificationService(new HttpClient(new UnreachableOllamaHandler()));
        var processor = new MailProcessor(classifier, rules: null);
        var pdf = EmbeddedFilePdf.Create("Rechnung 2026-4711", "factur-x.xml", Encoding.UTF8.GetBytes(EInvoiceReaderTests.CiiInvoice));

        var document = Assert.Single(await CollectAsync(processor, [Mail(1, Binary("rechnung.pdf", pdf))]));

        Assert.True(document.IsInvoice);
        Assert.Equal(1234.49m, document.InvoiceAmount);
        Assert.Equal("2026-12-05", document.InvoiceDate);
        Assert.Equal("Beispiel Bürobedarf AG", document.InvoiceIssuer);
        Assert.Equal("2026-4711", document.InvoiceNumber);
        Assert.Equal(EInvoiceReader.MatchedRuleName, document.MatchedRule);
        Assert.Contains("Rechnung 2026-4711", document.DocumentText);
        Assert.Equal(pdf, document.AttachmentData);
    }

    [Fact]
    public async Task WhenPdfWithoutTextEmbedsEInvoiceThenItIsClassifiedNotCountedAsScan()
    {
        var classifier = new ClassificationService(new HttpClient(new UnreachableOllamaHandler()));
        var processor = new MailProcessor(classifier, rules: null);
        var pdf = EmbeddedFilePdf.Create("", "zugferd-invoice.xml", Encoding.UTF8.GetBytes(EInvoiceReaderTests.UblInvoice));

        var document = Assert.Single(await CollectAsync(processor, [Mail(1, Binary("scan.pdf", pdf))]));

        Assert.True(document.IsInvoice);
        Assert.Equal(399.80m, document.InvoiceAmount);
        Assert.Equal(0, processor.PdfsWithoutText);
    }

    [Fact]
    public async Task WhenPdfHasNoEmbeddedEInvoiceThenClassifierGetsNone()
    {
        var classifier = ClassifierByText();
        var processor = new MailProcessor(classifier, rules: null);

        await CollectAsync(processor, [Mail(1, Binary("rechnung.pdf", CreatePdf("Rechnung 2026-17")))]);

        Assert.Null(Assert.Single(classifier.Inputs).EmbeddedEInvoice);
    }

    [Fact]
    public async Task WhenAttachmentExceedsSizeLimitThenItIsCachedUncheckedWithoutDataAndProcessingContinues()
    {
        var classifier = ClassifierByText();
        var processor = new MailProcessor(classifier, rules: null, maxAttachmentBytes: 1000);
        var messages = new List<string>();
        var tooLarge = new byte[1001];
        Array.Fill(tooLarge, (byte)'R');

        var documents = new List<CachedDocument>();
        await foreach (var document in processor.ProcessAsync(
            7, [Mail(1, Binary("riesig.pdf", tooLarge)), Mail(2, Text("b.txt", "Rechnung B"))], new SynchronousProgress(messages.Add)))
        {
            documents.Add(document);
        }

        Assert.Equal(2, documents.Count);
        Assert.Equal("riesig.pdf", documents[0].AttachmentName);
        Assert.False(documents[0].IsInvoice);
        Assert.Empty(documents[0].AttachmentData);
        Assert.Empty(documents[0].DocumentText);
        Assert.True(documents[1].IsInvoice);
        Assert.Equal(1, processor.UncheckedAttachments);
        Assert.Equal(2u, processor.LastCompletedUid);
        Assert.Equal("Rechnung B", Assert.Single(classifier.Inputs).DocumentText);
        Assert.Contains(messages, m => m.Contains("riesig.pdf") && m.Contains("nicht geprüft"));
    }

    [Fact]
    public async Task WhenAttachmentIsExactlyAtSizeLimitThenItIsClassified()
    {
        var classifier = ClassifierByText();
        var processor = new MailProcessor(classifier, rules: null, maxAttachmentBytes: 1000);
        var content = "Rechnung " + new string('x', 991);

        var document = Assert.Single(await CollectAsync(processor, [Mail(1, Binary("rechnung.txt", Encoding.ASCII.GetBytes(content)))]));

        Assert.True(document.IsInvoice);
        Assert.Equal(1000, document.AttachmentData.Length);
        Assert.Equal(content, Assert.Single(classifier.Inputs).DocumentText);
        Assert.Equal(0, processor.UncheckedAttachments);
    }

    [Fact]
    public async Task WhenBase64AttachmentIsLargerEncodedThanLimitThenDecodedSizeCounts()
    {
        var classifier = ClassifierByText();
        var processor = new MailProcessor(classifier, rules: null, maxAttachmentBytes: 1000);
        var data = Encoding.ASCII.GetBytes("Rechnung " + new string('x', 991));
        var encoded = Encoding.ASCII.GetBytes(Convert.ToBase64String(data, Base64FormattingOptions.InsertLineBreaks));
        var part = new MimePart("text", "plain")
        {
            Content = new MimeContent(new MemoryStream(encoded), ContentEncoding.Base64),
            ContentTransferEncoding = ContentEncoding.Base64
        };

        var document = Assert.Single(await CollectAsync(processor,
            [Mail(1, new AttachmentSource("rechnung.txt", _ => Task.FromResult<MimePart?>(part)))]));

        Assert.True(encoded.Length > 1000);
        Assert.True(document.IsInvoice);
        Assert.Equal(data, document.AttachmentData);
    }

    [Fact]
    public async Task WhenPdfIsZipBombThenItIsCachedUncheckedAndProcessingContinues()
    {
        var classifier = ClassifierByText();
        var processor = new MailProcessor(classifier, rules: null);
        var bomb = EmbeddedFilePdf.CreateWithEncodedContent(
            "FlateDecode", EmbeddedFilePdf.DeflatedZeros(PdfTextExtractor.MaxDecodedBytes + 1024 * 1024));

        var documents = await CollectAsync(processor, [Mail(1, Binary("bombe.pdf", bomb)), Mail(2, Text("b.txt", "Rechnung B"))]);

        Assert.Equal(2, documents.Count);
        Assert.False(documents[0].IsInvoice);
        Assert.Equal(bomb, documents[0].AttachmentData);
        Assert.True(documents[1].IsInvoice);
        Assert.Equal(1, processor.UncheckedAttachments);
        Assert.Single(classifier.Inputs);
    }

    [Fact]
    public async Task WhenPdfHasXrefStreamBombThenItIsCachedUncheckedAndProcessingContinues()
    {
        var classifier = ClassifierByText();
        var processor = new MailProcessor(classifier, rules: null);
        var bomb = EmbeddedFilePdf.CreateWithXrefStream(
            "Rechnung A", "anhang.xml", "Anhang"u8.ToArray(),
            deflatedXref: EmbeddedFilePdf.DeflatedZeros(PdfTextExtractor.MaxDecodedBytes + 1024 * 1024));

        var documents = await CollectAsync(processor, [Mail(1, Binary("bombe.pdf", bomb)), Mail(2, Text("b.txt", "Rechnung B"))]);

        Assert.Equal(2, documents.Count);
        Assert.False(documents[0].IsInvoice);
        Assert.Equal(bomb, documents[0].AttachmentData);
        Assert.True(documents[1].IsInvoice);
        Assert.Equal(1, processor.UncheckedAttachments);
        Assert.Single(classifier.Inputs);
    }

    [Fact]
    public async Task WhenXmlAttachmentIsNamedFacturXThenItIsNotTreatedAsEmbedded()
    {
        var classifier = ClassifierByText();
        var processor = new MailProcessor(classifier, rules: null);

        await CollectAsync(processor, [Mail(1, Text("factur-x.xml", "Rechnung"))]);

        Assert.Null(Assert.Single(classifier.Inputs).EmbeddedEInvoice);
    }
}
