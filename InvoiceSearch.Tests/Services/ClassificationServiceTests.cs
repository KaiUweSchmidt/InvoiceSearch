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

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            LastPrompt = JsonDocument.Parse(body).RootElement.GetProperty("prompt").GetString();

            var response = JsonSerializer.Serialize(new { response = modelJson, done = true });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            };
        }
    }

    private const string NonInvoiceJson = """{"isInvoice": false, "amount": 42.5, "invoiceDate": "2024-05-01", "issuer": "Telekom"}""";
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
        var service = new ClassificationService(new HttpClient(new StatusHandler(HttpStatusCode.InternalServerError)));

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
}
