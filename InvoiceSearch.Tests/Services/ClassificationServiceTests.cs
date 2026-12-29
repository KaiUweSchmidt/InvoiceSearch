using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using InvoiceSearch.Models;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class ClassificationServiceTests
{
    private sealed class StubOllamaHandler(string modelJson) : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public string? LastPrompt { get; private set; }
        public int? LastContextLength { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var root = JsonDocument.Parse(body).RootElement;
            LastPrompt = root.GetProperty("prompt").GetString();
            LastContextLength = root.GetProperty("options").GetProperty("num_ctx").GetInt32();

            var response = JsonSerializer.Serialize(new { response = modelJson, done = true });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            };
        }
    }

    private const string NonInvoiceJson = """{"isInvoice": false, "amount": 42.5, "invoiceDate": "2024-05-01", "issuer": "Telekom"}""";
    private const string InvoiceText = "Stadtwerke Rechnung, Gesamtbetrag 99,90 EUR";
    private const string InvoiceJson = """{"isInvoice": true, "amount": 99.9, "invoiceDate": "2024-05-02", "issuer": "Stadtwerke"}""";

    private static (ClassificationService Service, StubOllamaHandler Handler) Create(string modelJson)
    {
        var handler = new StubOllamaHandler(modelJson);
        return (new ClassificationService(new HttpClient(handler)), handler);
    }

    private static ClassificationRule Rule(string name, string pattern, string action)
        => new() { Name = name, Pattern = pattern, Action = action };

    [Fact]
    public async Task WhenExcludeRuleMatchesThenOllamaIsNotCalledAndResultIsNoInvoice()
    {
        var (service, handler) = Create(InvoiceJson);
        var rules = new[] { Rule("Lohn", "gehaltsabrechnung", ClassificationRuleMatcher.ExcludeAction) };

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("Ihre Gehaltsabrechnung"), rules);

        Assert.Equal(0, handler.CallCount);
        Assert.NotNull(result);
        Assert.False(result.IsInvoice);
        Assert.Equal("Lohn", result.MatchedRule);
    }

    [Fact]
    public async Task WhenExcludeRuleMatchesSubjectThenOllamaIsNotCalled()
    {
        var (service, handler) = Create(InvoiceJson);
        var rules = new[] { Rule("Newsletter", "newsletter", ClassificationRuleMatcher.ExcludeAction) };

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Rechnung 123", Subject: "Unser Newsletter"), rules);

        Assert.Equal(0, handler.CallCount);
        Assert.False(result!.IsInvoice);
    }

    [Fact]
    public async Task WhenIncludeRuleMatchesThenInvoiceIsForcedAndModelExtractsFields()
    {
        var (service, handler) = Create(NonInvoiceJson);
        var rules = new[] { Rule("Telekom", "telekom", ClassificationRuleMatcher.IncludeAction) };

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("Telekom Abrechnung"), rules);

        Assert.Equal(1, handler.CallCount);
        Assert.NotNull(result);
        Assert.True(result.IsInvoice);
        Assert.Equal(42.5m, result.Amount);
        Assert.Equal("2024-05-01", result.InvoiceDate);
        Assert.Equal("Telekom", result.Issuer);
        Assert.Equal("Telekom", result.MatchedRule);
    }

    [Fact]
    public async Task WhenNoRuleMatchesThenModelDecides()
    {
        var (service, handler) = Create(NonInvoiceJson);
        var rules = new[] { Rule("Telekom", "vodafone", ClassificationRuleMatcher.IncludeAction) };

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("Telekom Abrechnung"), rules);

        Assert.Equal(1, handler.CallCount);
        Assert.False(result!.IsInvoice);
        Assert.Null(result.MatchedRule);
    }

    [Fact]
    public async Task WhenRulesExistThenTheyAreStillPassedToThePromptAsHint()
    {
        var (service, handler) = Create(InvoiceJson);
        var rules = new[] { Rule("Werbung", "rabatt", ClassificationRuleMatcher.ExcludeAction) };

        await service.AnalyzeDocumentTextAsync("Stadtwerke Rechnung", rules);

        Assert.Contains("- Exclude: documents matching \"rabatt\" (Werbung)", handler.LastPrompt);
    }

    private static readonly SimilarDecision s_similarNonInvoice = new("lohn-januar.pdf", IsInvoice: false, Similarity: 0.93);

    [Fact]
    public async Task WhenSimilarManualDecisionExistsThenPromptContainsHintWithoutAttachmentName()
    {
        var (service, handler) = Create(NonInvoiceJson);

        await service.AnalyzeDocumentAsync(new ClassificationInput("Gehaltsnachweis", SimilarDecision: s_similarNonInvoice), []);

        Assert.Contains("similarity 93 %", handler.LastPrompt);
        Assert.Contains("classified by the user by hand as NOT an invoice", handler.LastPrompt);
        Assert.DoesNotContain("lohn-januar.pdf", handler.LastPrompt);
    }

    [Fact]
    public async Task WhenModelFollowsSimilarManualDecisionThenRuleColumnNamesTheExample()
    {
        var (service, _) = Create(NonInvoiceJson);

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("Gehaltsnachweis", SimilarDecision: s_similarNonInvoice), []);

        Assert.False(result!.IsInvoice);
        Assert.Equal("Ähnlich wie \"lohn-januar.pdf\" (manuell, 93 %)", result.MatchedRule);
    }

    [Fact]
    public async Task WhenModelContradictsSimilarManualDecisionThenRuleColumnMarksTheDeviation()
    {
        var (service, _) = Create(InvoiceJson);

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(InvoiceText, SimilarDecision: s_similarNonInvoice), []);

        Assert.True(result!.IsInvoice);
        Assert.Equal("Abweichend von \"lohn-januar.pdf\" (manuell, 93 %)", result.MatchedRule);
    }

    [Fact]
    public async Task WhenRuleMatchesThenItTakesPrecedenceOverSimilarManualDecision()
    {
        var (service, handler) = Create(NonInvoiceJson);
        var rules = new[] { Rule("Telekom", "telekom", ClassificationRuleMatcher.IncludeAction) };

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Telekom Abrechnung", SimilarDecision: s_similarNonInvoice), rules);

        Assert.True(result!.IsInvoice);
        Assert.Equal("Telekom", result.MatchedRule);
        Assert.DoesNotContain("Hint from the user's own decisions", handler.LastPrompt);
    }

    [Fact]
    public async Task WhenDocumentIsEInvoiceThenItTakesPrecedenceOverSimilarManualDecision()
    {
        var (service, handler) = Create(NonInvoiceJson);

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput(EInvoiceReaderTests.CiiInvoice, SimilarDecision: s_similarNonInvoice), []);

        Assert.Equal(0, handler.CallCount);
        Assert.True(result!.IsInvoice);
        Assert.Equal(EInvoiceReader.MatchedRuleName, result.MatchedRule);
    }

    [Fact]
    public async Task WhenNoSimilarManualDecisionExistsThenPromptHasNoHint()
    {
        var (service, handler) = Create(NonInvoiceJson);

        await service.AnalyzeDocumentAsync(new ClassificationInput("Gehaltsnachweis"), []);

        Assert.DoesNotContain("Hint from the user's own decisions", handler.LastPrompt);
    }

    private sealed class StatusHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status));
    }

    [Fact]
    public async Task WhenModelAnswerIsNoValidJsonThenResultIsNull()
    {
        var (service, handler) = Create("Das ist eine Rechnung.");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("Stadtwerke Rechnung"), []);

        Assert.Null(result);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task WhenOllamaAnswersWithServerErrorThenHttpRequestExceptionIsThrown()
    {
        var service = new ClassificationService(
            new HttpClient(new StatusHandler(HttpStatusCode.InternalServerError)), retryDelays: []);

        await Assert.ThrowsAsync<HttpRequestException>(
            () => service.AnalyzeDocumentAsync(new ClassificationInput("Stadtwerke Rechnung"), []));
    }

    [Fact]
    public async Task WhenDocumentTextIsEmptyThenResultIsNullWithoutModelCall()
    {
        var (service, handler) = Create(InvoiceJson);

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("  "), []);

        Assert.Null(result);
        Assert.Equal(0, handler.CallCount);
    }

    [Fact]
    public async Task WhenIncludeRuleMatchesThenPromptConfirmsInvoiceAndListsRule()
    {
        var (service, handler) = Create(InvoiceJson);
        var rules = new[] { Rule("Telekom", "telekom", ClassificationRuleMatcher.IncludeAction) };

        await service.AnalyzeDocumentAsync(new ClassificationInput("Telekom Abrechnung"), rules);

        Assert.Contains("- Include: documents matching \"telekom\" (Telekom)", handler.LastPrompt);
        Assert.Contains("A user-defined rule has confirmed that this document is an invoice", handler.LastPrompt);
    }

    [Fact]
    public async Task WhenNoRuleMatchesThenPromptHasNoInvoiceConfirmation()
    {
        var (service, handler) = Create(InvoiceJson);
        var rules = new[] { Rule("Werbung", "rabatt", ClassificationRuleMatcher.ExcludeAction) };

        await service.AnalyzeDocumentAsync(new ClassificationInput("Stadtwerke Rechnung"), rules);

        Assert.DoesNotContain("has confirmed that this document is an invoice", handler.LastPrompt);
    }

    [Fact]
    public async Task WhenNoRulesExistThenPromptHasNoRuleSectionButContainsDocumentText()
    {
        var (service, handler) = Create(InvoiceJson);

        await service.AnalyzeDocumentAsync(new ClassificationInput("Stadtwerke Rechnung 4711"), null);

        Assert.DoesNotContain("Additional user-defined classification rules", handler.LastPrompt);
        Assert.Contains("Stadtwerke Rechnung 4711", handler.LastPrompt);
    }

    [Fact]
    public async Task WhenModelAnswerIsValidThenAllFieldsAreRead()
    {
        var (service, _) = Create(InvoiceJson);

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(InvoiceText), []);

        Assert.Equal(new InvoiceAnalysis(true, 99.9m, "2024-05-02", "Stadtwerke"), result);
    }

    [Fact]
    public async Task WhenModelReturnsInvoiceNumberThenItIsRead()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": 99.9, "invoiceDate": "2024-05-02", "issuer": "Stadtwerke", "invoiceNumber": " SW-2024-17 "}""");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput($"{InvoiceText}, Rechnungsnummer SW-2024-17"), []);

        Assert.Equal(new InvoiceAnalysis(true, 99.9m, "2024-05-02", "Stadtwerke", "SW-2024-17"), result);
    }

    [Theory]
    [InlineData("\"invoiceNumber\": \"unknown\"")]
    [InlineData("\"invoiceNumber\": {\"value\": \"RE-1\"}")]
    [InlineData("\"invoiceNumber\": false")]
    public async Task WhenInvoiceNumberIsUnusableThenNumberIsNullAndAnalysisSurvives(string numberJson)
    {
        var (service, _) = Create($$"""{"isInvoice": true, "amount": 99.9, {{numberJson}}, "issuer": "Stadtwerke"}""");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(InvoiceText), []);

        Assert.Equal(new InvoiceAnalysis(true, 99.9m, null, "Stadtwerke"), result);
    }

    [Fact]
    public async Task WhenModelIsAskedThenPromptRequestsInvoiceNumber()
    {
        var (service, handler) = Create(InvoiceJson);
        var rules = new[] { Rule("Telekom", "telekom", ClassificationRuleMatcher.IncludeAction) };

        await service.AnalyzeDocumentAsync(new ClassificationInput("Telekom Rechnung"), rules);

        Assert.Contains("\"invoiceNumber\": \"<invoice number>\"", handler.LastPrompt);
        Assert.Contains("Extract amount, invoiceDate, issuer and invoiceNumber.", handler.LastPrompt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task WhenModelResponseIsEmptyThenResultIsNull(string modelJson)
    {
        var (service, _) = Create(modelJson);

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("Stadtwerke Rechnung"), []);

        Assert.Null(result);
    }

    [Theory]
    [InlineData("678.45", 678.45)]
    [InlineData("678,45", 678.45)]
    [InlineData("1.234,56 EUR", 1234.56)]
    [InlineData("€ 1,234.56", 1234.56)]
    [InlineData("1.234.567", 1234567)]
    [InlineData("1234", 1234)]
    [InlineData("1.234", 1234)]
    [InlineData("1,234 EUR", 1234)]
    [InlineData("12.5", 12.5)]
    public async Task WhenAmountIsStringThenItIsParsed(string amount, double expected)
    {
        var (service, _) = Create($$"""{"isInvoice": true, "amount": "{{amount}}", "invoiceDate": "2024-05-02", "issuer": "Stadtwerke"}""");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("Stadtwerke Rechnung"), []);

        Assert.NotNull(result);
        Assert.True(result.IsInvoice);
        Assert.Equal((decimal)expected, result.Amount);
        Assert.Equal("Stadtwerke", result.Issuer);
    }

    [Theory]
    [InlineData("\"amount\": \"unbekannt\"")]
    [InlineData("\"amount\": \"\"")]
    [InlineData("\"amount\": null")]
    [InlineData("\"amount\": true")]
    [InlineData("\"amount\": {\"value\": 1}")]
    public async Task WhenAmountIsUnusableThenAmountIsNullAndAnalysisSurvives(string amountJson)
    {
        var (service, _) = Create($$"""{"isInvoice": true, {{amountJson}}, "invoiceDate": "2024-05-02", "issuer": "Stadtwerke"}""");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("Stadtwerke Rechnung"), []);

        Assert.NotNull(result);
        Assert.True(result.IsInvoice);
        Assert.Null(result.Amount);
        Assert.Equal("2024-05-02", result.InvoiceDate);
    }

    [Fact]
    public async Task WhenModelAnswerIsWrappedInMarkdownCodeBlockThenItIsParsed()
    {
        var (service, _) = Create("```json\n" + InvoiceJson + "\n```");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("Stadtwerke Rechnung"), []);

        Assert.Equal(99.9m, result?.Amount);
        Assert.True(result!.IsInvoice);
    }

    [Fact]
    public async Task WhenDocumentIsUblEInvoiceThenFieldsAreReadWithoutOllama()
    {
        var service = new ClassificationService(new HttpClient(new StatusHandler(HttpStatusCode.ServiceUnavailable)));

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(EInvoiceReaderTests.UblInvoice), []);

        Assert.Equal(new InvoiceAnalysis(true, 399.80m, "2026-11-03", "Muster Haustechnik GmbH & Co. KG", "RE-2026-0815") { MatchedRule = EInvoiceReader.MatchedRuleName }, result);
    }

    [Fact]
    public async Task WhenDocumentIsCiiEInvoiceThenFieldsAreReadWithoutOllama()
    {
        var (service, handler) = Create(NonInvoiceJson);

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(EInvoiceReaderTests.CiiInvoice), []);

        Assert.Equal(0, handler.CallCount);
        Assert.Equal(new InvoiceAnalysis(true, 1234.49m, "2026-12-05", "Beispiel Bürobedarf AG", "2026-4711") { MatchedRule = EInvoiceReader.MatchedRuleName }, result);
    }

    [Fact]
    public async Task WhenExcludeRuleMatchesEInvoiceThenItIsNoInvoice()
    {
        var (service, handler) = Create(InvoiceJson);
        var rules = new[] { Rule("Haustechnik", "muster haustechnik", ClassificationRuleMatcher.ExcludeAction) };

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(EInvoiceReaderTests.UblInvoice), rules);

        Assert.Equal(0, handler.CallCount);
        Assert.False(result!.IsInvoice);
        Assert.Equal("Haustechnik", result.MatchedRule);
    }

    [Fact]
    public async Task WhenIncludeRuleMatchesEInvoiceThenRuleNameIsShownAndFieldsComeFromXml()
    {
        var (service, handler) = Create(NonInvoiceJson);
        var rules = new[] { Rule("Büro", "bürobedarf", ClassificationRuleMatcher.IncludeAction) };

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(EInvoiceReaderTests.CiiInvoice), rules);

        Assert.Equal(0, handler.CallCount);
        Assert.True(result!.IsInvoice);
        Assert.Equal(1234.49m, result.Amount);
        Assert.Equal("Büro", result.MatchedRule);
    }

    [Fact]
    public async Task WhenDocumentIsOtherXmlThenModelDecidesAsBefore()
    {
        var (service, handler) = Create(InvoiceJson);
        const string xml = """<?xml version="1.0"?><order xmlns="urn:example:order"><total>99.90</total></order>""";

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(xml), []);

        Assert.Equal(1, handler.CallCount);
        Assert.Contains("urn:example:order", handler.LastPrompt);
        Assert.Equal(new InvoiceAnalysis(true, 99.9m, "2024-05-02", "Stadtwerke") { IsIssuerUncertain = true }, result);
    }

    [Fact]
    public async Task WhenEInvoiceXmlIsBrokenThenModelDecidesAsBefore()
    {
        var (service, handler) = Create(NonInvoiceJson);
        var broken = EInvoiceReaderTests.UblInvoice[..(EInvoiceReaderTests.UblInvoice.Length / 2)];

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(broken), []);

        Assert.Equal(1, handler.CallCount);
        Assert.False(result!.IsInvoice);
        Assert.Null(result.MatchedRule);
    }

    [Fact]
    public async Task WhenPdfEmbedsEInvoiceThenFieldsComeFromXmlWithoutOllama()
    {
        var (service, handler) = Create(NonInvoiceJson);

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Sichtbare Rechnung", EmbeddedEInvoice: EInvoiceReaderTests.CiiInvoice), []);

        Assert.Equal(0, handler.CallCount);
        Assert.Equal(new InvoiceAnalysis(true, 1234.49m, "2026-12-05", "Beispiel Bürobedarf AG", "2026-4711") { MatchedRule = EInvoiceReader.MatchedRuleName }, result);
    }

    [Fact]
    public async Task WhenPdfWithoutTextEmbedsEInvoiceThenFieldsComeFromXml()
    {
        var (service, handler) = Create(NonInvoiceJson);

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("", EmbeddedEInvoice: EInvoiceReaderTests.UblInvoice), []);

        Assert.Equal(0, handler.CallCount);
        Assert.Equal(399.80m, result?.Amount);
    }

    [Fact]
    public async Task WhenExcludeRuleMatchesVisibleTextOfZugferdPdfThenItIsNoInvoice()
    {
        var (service, handler) = Create(InvoiceJson);
        var rules = new[] { Rule("Newsletter", "newsletter", ClassificationRuleMatcher.ExcludeAction) };

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Newsletter Dezember", EmbeddedEInvoice: EInvoiceReaderTests.CiiInvoice), rules);

        Assert.Equal(0, handler.CallCount);
        Assert.False(result!.IsInvoice);
        Assert.Equal("Newsletter", result.MatchedRule);
    }

    [Fact]
    public async Task WhenEmbeddedXmlIsNoEInvoiceThenModelDecidesOnVisibleText()
    {
        var (service, handler) = Create(InvoiceJson);

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput(InvoiceText, EmbeddedEInvoice: "<order xmlns=\"urn:example:order\"/>"), []);

        Assert.Equal(1, handler.CallCount);
        Assert.Contains(InvoiceText, handler.LastPrompt);
        Assert.Equal(new InvoiceAnalysis(true, 99.9m, "2024-05-02", "Stadtwerke"), result);
    }

    [Fact]
    public async Task WhenModelAnswerIsJsonNullThenResultIsNull()
    {
        var (service, _) = Create("null");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("Stadtwerke Rechnung"), []);

        Assert.Null(result);
    }

    [Fact]
    public async Task WhenModelSwapsDayAndMonthOfGermanSlashDateThenDateIsCorrected()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": 12.5, "invoiceDate": "2026-09-11", "issuer": "Muster Software GmbH"}""");

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Rechnung Muster Software GmbH, Belegdatum 09/11/2026, Gesamtbetrag 12,50 EUR inkl. MwSt"), []);

        Assert.Equal("2026-11-09", result!.InvoiceDate);
    }

    [Fact]
    public async Task WhenEnglishDateIsAmbiguousAndModelDateLiesAfterReceiptThenReadingBeforeReceiptIsTaken()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": 80, "invoiceDate": "2026-05-03", "issuer": "Example Trading Ltd"}""");

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Example Trading Ltd, Invoice date: 05/03/2026, Total due 80.00 GBP", ReceivedDate: new DateTime(2026, 3, 15)), []);

        Assert.Equal("2026-03-05", result!.InvoiceDate);
    }

    [Fact]
    public async Task WhenPromptIsBuiltThenItExplainsGermanDayMonthOrder()
    {
        var (service, handler) = Create(InvoiceJson);

        await service.AnalyzeDocumentAsync(new ClassificationInput("Stadtwerke Rechnung"), []);

        Assert.Contains("day/month/year", handler.LastPrompt);
    }

    [Fact]
    public async Task WhenAmountIsNotInDocumentTextThenItIsKeptButMarkedUncertain()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": 98.7, "invoiceDate": "2026-11-02", "issuer": "Muster Software GmbH"}""");

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Rechnung Muster Software GmbH vom 02.11.2026, Gesamtbetrag 89,00 EUR"), []);

        Assert.Equal(98.7m, result!.Amount);
        Assert.True(result.IsAmountUncertain);
    }

    [Fact]
    public async Task WhenAmountIsInDocumentTextWithThousandsSeparatorThenItIsCertain()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": 1234.56, "invoiceDate": "2026-11-02", "issuer": "Muster Software GmbH"}""");

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Rechnung Muster Software GmbH, Gesamtbetrag 1.234,56 EUR"), []);

        Assert.False(result!.IsAmountUncertain);
    }

    [Fact]
    public async Task WhenModelReturnsNoAmountThenNothingIsMarkedUncertain()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": null, "invoiceDate": "2026-11-02", "issuer": "Muster Software GmbH"}""");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("Rechnung Muster Software GmbH"), []);

        Assert.Null(result!.Amount);
        Assert.False(result.IsAmountUncertain);
    }

    [Fact]
    public async Task WhenFreeTrialInvoiceIsAnsweredWithZeroThenAmountIsCertain()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": 0, "invoiceDate": "2026-11-02", "issuer": "Beispiel Streaming AG"}""");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(
            "Beispiel Streaming AG, Rechnung 2026-77, Testphase November: Gesamtbetrag 0,00 EUR. "
            + "Ab dem 01.12.2026 berechnen wir 12,99 EUR monatlich."), []);

        Assert.Equal(0m, result!.Amount);
        Assert.False(result.IsAmountUncertain);
    }

    [Theory]
    [InlineData("123.45")]
    [InlineData("0")]
    [InlineData("0.0")]
    public async Task WhenStockAmountIsNotInDocumentTextThenItIsDropped(string amountJson)
    {
        var (service, _) = Create($$"""{"isInvoice": true, "amount": {{amountJson}}, "invoiceDate": "2026-11-02", "issuer": "Muster Software GmbH"}""");

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Rechnung Muster Software GmbH vom 02.11.2026, Betrag siehe Anlage"), []);

        Assert.True(result!.IsInvoice);
        Assert.Null(result.Amount);
        Assert.False(result.IsAmountUncertain);
        Assert.Equal("Muster Software GmbH", result.Issuer);
    }

    [Fact]
    public async Task WhenStockAmountIsInDocumentTextThenItIsKept()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": 123.45, "invoiceDate": "2026-11-02", "issuer": "Muster Software GmbH"}""");

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Rechnung Muster Software GmbH, Gesamtbetrag 123,45 EUR"), []);

        Assert.Equal(123.45m, result!.Amount);
        Assert.False(result.IsAmountUncertain);
    }

    [Fact]
    public async Task WhenIssuerAndNumberAreNotInDocumentTextThenTheyAreKeptButMarkedUncertain()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": 89.0, "invoiceDate": "2026-11-02", "issuer": "Erfunden Handels AG", "invoiceNumber": "INV-555"}""");

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Muster Software GmbH, Rechnung RE-2026-0042 vom 02.11.2026, Gesamtbetrag 89,00 EUR"), []);

        Assert.Equal("Erfunden Handels AG", result!.Issuer);
        Assert.Equal("INV-555", result.InvoiceNumber);
        Assert.True(result.IsIssuerUncertain);
        Assert.True(result.IsInvoiceNumberUncertain);
        Assert.False(result.IsAmountUncertain);
    }

    [Fact]
    public async Task WhenIssuerAndNumberAreInDocumentTextWithOtherSpellingThenTheyAreCertain()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": 89.0, "invoiceDate": "2026-11-02", "issuer": "Muster Software", "invoiceNumber": "re 2026 0042"}""");

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("MUSTER SOFTWARE GmbH, Rechnung RE-2026-0042 vom 02.11.2026, Gesamtbetrag 89,00 EUR"), []);

        Assert.False(result!.IsIssuerUncertain);
        Assert.False(result.IsInvoiceNumberUncertain);
    }

    [Fact]
    public async Task WhenModelReturnsNoIssuerAndNumberThenNothingIsMarkedUncertain()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": 89.0, "invoiceDate": "2026-11-02", "issuer": null, "invoiceNumber": null}""");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("Rechnung, Gesamtbetrag 89,00 EUR"), []);

        Assert.False(result!.IsIssuerUncertain);
        Assert.False(result.IsInvoiceNumberUncertain);
    }

    [Fact]
    public async Task WhenIncludeRuleForcesInvoiceThenModelIssuerIsCheckedToo()
    {
        var (service, _) = Create("""{"isInvoice": false, "amount": 89.0, "invoiceDate": "2026-11-02", "issuer": "Erfunden Handels AG", "invoiceNumber": "RE-2026-0042"}""");
        var rules = new[] { Rule("Muster", "muster software", ClassificationRuleMatcher.IncludeAction) };

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Muster Software GmbH, Rechnung RE-2026-0042, Gesamtbetrag 89,00 EUR"), rules);

        Assert.True(result!.IsInvoice);
        Assert.True(result.IsIssuerUncertain);
        Assert.False(result.IsInvoiceNumberUncertain);
    }

    [Fact]
    public async Task WhenEInvoiceIssuerAndNumberAreNotInVisibleTextThenTheyAreNotMarkedUncertain()
    {
        var (service, _) = Create(NonInvoiceJson);

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Sichtbare Rechnung ohne Angaben", EmbeddedEInvoice: EInvoiceReaderTests.CiiInvoice), []);

        Assert.NotNull(result!.Issuer);
        Assert.False(result.IsIssuerUncertain);
        Assert.False(result.IsInvoiceNumberUncertain);
    }

    [Fact]
    public async Task WhenModelReturnsPromptPlaceholdersThenTheyAreDropped()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": "<total amount as number>", "invoiceDate": "<yyyy-MM-dd>", "issuer": " <issuer name> ", "invoiceNumber": "<invoice number>"}""");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput("Rechnung ohne lesbare Angaben"), []);

        Assert.Equal(new InvoiceAnalysis(true, null, null, null, null), result);
    }

    [Theory]
    [InlineData("""{"isInvoice": true, "amount": 99.9, "invoiceDate": 20240502, "issuer": 4711, "invoiceNumber": "RE-7"}""")]
    [InlineData("""{"isInvoice": true, "amount": 99.9, "invoiceDate": {"day": 2}, "issuer": ["Stadtwerke"], "invoiceNumber": "RE-7"}""")]
    [InlineData("""{"isInvoice": true, "amount": 99.9, "invoiceDate": ["2024-05-02"], "issuer": {"name": "Stadtwerke"}, "invoiceNumber": "RE-7"}""")]
    public async Task WhenModelReturnsWrongTypesForIssuerAndDateThenTheyAreNullAndAnalysisIsKept(string modelJson)
    {
        var (service, _) = Create(modelJson);

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput($"{InvoiceText}, Rechnung RE-7"), []);

        Assert.Equal(new InvoiceAnalysis(true, 99.9m, null, null, "RE-7"), result);
    }

    [Fact]
    public async Task WhenModelReturnsControlCharactersInIssuerThenTheyAreRemoved()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": 99.9, "invoiceDate": "2024-05-02", "issuer": "Stadt\u202Ewerke\n\u0007GmbH"}""");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(InvoiceText), []);

        Assert.Equal("Stadt werke GmbH", result!.Issuer);
    }

    [Fact]
    public async Task WhenModelReturnsValidAnswerThenItIsUnchanged()
    {
        var (service, _) = Create("""{"isInvoice": true, "amount": 99.9, "invoiceDate": "2024-05-02", "issuer": "Stadtwerke", "invoiceNumber": "RE-2024-7"}""");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput($"{InvoiceText}, Rechnung RE-2024-7"), []);

        Assert.Equal(new InvoiceAnalysis(true, 99.9m, "2024-05-02", "Stadtwerke", "RE-2024-7"), result);
    }

    [Fact]
    public async Task WhenModelReturnsNoUsableInvoiceDecisionThenResultIsNull()
    {
        var (service, _) = Create("""{"isInvoice": "vielleicht", "amount": 99.9, "invoiceDate": "2024-05-02", "issuer": "Stadtwerke"}""");

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(InvoiceText), []);

        Assert.Null(result);
    }

    [Fact]
    public async Task WhenPromptIsBuiltThenItContainsNoRealisticExampleValues()
    {
        var (service, handler) = Create(InvoiceJson);

        await service.AnalyzeDocumentAsync(new ClassificationInput(InvoiceText), []);

        Assert.DoesNotContain("123.45", handler.LastPrompt);
        Assert.DoesNotContain("2024-01-15", handler.LastPrompt);
        Assert.DoesNotContain("Company Name GmbH", handler.LastPrompt);
        Assert.DoesNotContain("RE-2024-0815", handler.LastPrompt);
        Assert.Contains("\"issuer\": \"<issuer name>\"", handler.LastPrompt);
    }

    [Fact]
    public async Task WhenPromptIsBuiltThenAmountIsTheChargedTotalNotALaterPrice()
    {
        var (service, handler) = Create(InvoiceJson);

        await service.AnalyzeDocumentAsync(new ClassificationInput(InvoiceText), []);

        Assert.Contains("Ignore prices for later periods, recurring or future charges", handler.LastPrompt);
        Assert.Contains("an invoice over 0.00 has the amount 0", handler.LastPrompt);
        Assert.Contains("\"amount\" must be written in the document text", handler.LastPrompt);
    }

    private static string Lines(string prefix, int count)
        => string.Concat(Enumerable.Range(1, count).Select(i => $"{prefix} Zeile {i:D5} Position Beispielartikel\n"));

    [Fact]
    public void WhenTextIsWithinLimitThenItIsUnchanged()
    {
        var text = new string('x', ClassificationService.MaxModelTextLength);

        Assert.Same(text, ClassificationService.ShortenForModel(text));
    }

    [Fact]
    public void WhenTextIsTooLongThenStartAndEndAreKeptAndOmissionIsMarked()
    {
        var text = "Beispiel GmbH Rechnung RE-2026-1\n" + Lines("Mitte", 5000) + "Gesamtbetrag 4.711,00 EUR\n";

        var shortened = ClassificationService.ShortenForModel(text);

        Assert.StartsWith("Beispiel GmbH Rechnung RE-2026-1\n", shortened);
        Assert.EndsWith("Gesamtbetrag 4.711,00 EUR\n", shortened);
        Assert.Contains("characters of the document omitted", shortened);
        Assert.True(shortened.Length <= ClassificationService.MaxModelTextLength + 100);
    }

    [Fact]
    public void WhenTextIsShortenedThenCutsAreAtLineBreaksAndOmittedCountIsCorrect()
    {
        var text = Lines("Posten", 5000);

        var shortened = ClassificationService.ShortenForModel(text);

        var marker = System.Text.RegularExpressions.Regex.Match(shortened, @"\n\[\.\.\. (\d+) characters of the document omitted \.\.\.\]\n");
        Assert.True(marker.Success);
        var head = shortened[..marker.Index];
        var tail = shortened[(marker.Index + marker.Length)..];
        Assert.EndsWith("Beispielartikel", head);
        Assert.StartsWith("Posten Zeile", tail);
        Assert.Equal(text.Length, head.Length + int.Parse(marker.Groups[1].Value) + tail.Length);
    }

    [Fact]
    public void WhenTextHasNoLineBreaksThenItIsCutWithoutSplittingSurrogatePairs()
    {
        var text = string.Concat(Enumerable.Repeat("€😀", 20_000));

        var shortened = ClassificationService.ShortenForModel(text);

        Assert.True(shortened.Length < text.Length);
        for (var i = 0; i < shortened.Length; i++)
        {
            if (char.IsHighSurrogate(shortened[i]))
                Assert.True(char.IsSurrogatePair(shortened, i++));
            else
                Assert.False(char.IsLowSurrogate(shortened[i]));
        }
    }

    [Fact]
    public async Task WhenDocumentTextIsVeryLongThenPromptIsLimitedAndAnswerIsCheckedAgainstFullText()
    {
        var (service, handler) = Create("""{"isInvoice": true, "amount": 4711.0, "invoiceDate": "2026-11-02", "issuer": "Beispiel GmbH"}""");
        var text = "Beispiel GmbH Rechnung\n" + Lines("Mitte", 2000) + "Zwischensumme 4.711,00 EUR\n" + Lines("Mitte", 2000);

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(text), []);

        Assert.True(handler.LastPrompt!.Length < 20_000);
        Assert.DoesNotContain("4.711,00", handler.LastPrompt);
        Assert.False(result!.IsAmountUncertain);
    }

    [Fact]
    public async Task WhenIncludeRuleMatchesOmittedPartThenRuleStillApplies()
    {
        var (service, handler) = Create(NonInvoiceJson);
        var text = Lines("Mitte", 2000) + "Kundenkonto Stadtwerke Beispielstadt\n" + Lines("Mitte", 2000);
        var rules = new[] { Rule("Stadtwerke", "stadtwerke beispielstadt", ClassificationRuleMatcher.IncludeAction) };

        var result = await service.AnalyzeDocumentAsync(new ClassificationInput(text), rules);

        Assert.DoesNotContain("Kundenkonto Stadtwerke", handler.LastPrompt);
        Assert.True(result!.IsInvoice);
        Assert.Equal("Stadtwerke", result.MatchedRule);
    }

    [Fact]
    public async Task WhenModelIsAskedThenContextWindowOfLlama3IsRequested()
    {
        var (service, handler) = Create(InvoiceJson);

        await service.AnalyzeDocumentAsync(new ClassificationInput(InvoiceText), []);

        Assert.Equal(8192, handler.LastContextLength);
    }

    [Fact]
    public async Task WhenEInvoiceAmountIsNotInVisibleTextThenItIsNotMarkedUncertain()
    {
        var (service, _) = Create(NonInvoiceJson);

        var result = await service.AnalyzeDocumentAsync(
            new ClassificationInput("Sichtbare Rechnung ohne Betrag", EmbeddedEInvoice: EInvoiceReaderTests.CiiInvoice), []);

        Assert.Equal(1234.49m, result!.Amount);
        Assert.False(result.IsAmountUncertain);
    }
}