using System.Net;
using System.Net.Http;
using System.Text;
using InvoiceSearch.Models;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class OllamaRetryTests
{
    private static readonly TimeSpan[] s_noDelay = [TimeSpan.Zero, TimeSpan.Zero];

    private const string GenerateAnswer = """{"response":"{\"isInvoice\": false}","done":true}""";
    private const string EmbedAnswer = """{"embeddings":[[1.0]]}""";

    /// <summary>Answers with the given outcomes in turn and repeats the last one; <c>null</c> drops the connection.</summary>
    private sealed class SequenceHandler(string answer, params HttpStatusCode?[] outcomes) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            var status = outcomes[Math.Min(CallCount++, outcomes.Length - 1)]
                ?? throw new HttpRequestException("Connection reset");
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(answer, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class TimeoutHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            throw new TaskCanceledException("Timeout");
        }
    }

    private static Task<InvoiceAnalysis?> ClassifyAsync(
        HttpMessageHandler handler, IProgress<string>? progress = null,
        TimeSpan[]? delays = null, CancellationToken cancellationToken = default)
        => new ClassificationService(new HttpClient(handler), retryDelays: delays ?? s_noDelay, progress: progress)
            .AnalyzeDocumentAsync(new ClassificationInput("Stadtwerke Rechnung"), [], cancellationToken);

    private static Task<float[]> EmbedAsync(HttpMessageHandler handler)
        => new TextEmbeddingService(new HttpClient(handler), retryDelays: s_noDelay).EmbedAsync("Text", default);

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(null)]
    public async Task WhenGenerateFailsOnceThenItIsRepeatedAndSucceeds(HttpStatusCode? failure)
    {
        var handler = new SequenceHandler(GenerateAnswer, failure, HttpStatusCode.OK);

        var result = await ClassifyAsync(handler);

        Assert.NotNull(result);
        Assert.Equal(2, handler.CallCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(null)]
    public async Task WhenGenerateIsRepeatedThenTheSameRequestBodyIsSentAgain(HttpStatusCode? failure)
    {
        var handler = new SequenceHandler(GenerateAnswer, failure, HttpStatusCode.OK);

        await ClassifyAsync(handler);

        Assert.Equal(2, handler.Bodies.Count);
        Assert.Contains("Stadtwerke Rechnung", handler.Bodies[0]);
        Assert.Equal(handler.Bodies[0], handler.Bodies[1]);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(null)]
    public async Task WhenEmbedFailsOnceThenItIsRepeatedAndSucceeds(HttpStatusCode? failure)
    {
        var handler = new SequenceHandler(EmbedAnswer, failure, HttpStatusCode.OK);

        var vector = await EmbedAsync(handler);

        Assert.Equal([1f], vector);
        Assert.Equal(2, handler.CallCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(null)]
    public async Task WhenGenerateKeepsFailingThenHttpRequestExceptionIsThrownAfterTwoRepetitions(HttpStatusCode? failure)
    {
        var handler = new SequenceHandler(GenerateAnswer, failure);

        await Assert.ThrowsAsync<HttpRequestException>(() => ClassifyAsync(handler));

        Assert.Equal(3, handler.CallCount);
    }

    [Fact]
    public async Task WhenEmbedKeepsFailingThenHttpRequestExceptionIsThrownAfterTwoRepetitions()
    {
        var handler = new SequenceHandler(EmbedAnswer, HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<HttpRequestException>(() => EmbedAsync(handler));

        Assert.Equal(3, handler.CallCount);
    }

    [Fact]
    public async Task WhenModelIsNotInstalledThenRequestIsNotRepeated()
    {
        var handler = new SequenceHandler(EmbedAnswer, HttpStatusCode.NotFound);

        await Assert.ThrowsAsync<HttpRequestException>(() => EmbedAsync(handler));

        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task WhenRequestTimesOutThenItIsNotRepeated()
    {
        var handler = new TimeoutHandler();

        await Assert.ThrowsAsync<TaskCanceledException>(() => ClassifyAsync(handler));

        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task WhenRequestsAreRepeatedThenEachRepetitionIsReported()
    {
        var messages = new List<string>();
        var handler = new SequenceHandler(GenerateAnswer, HttpStatusCode.InternalServerError, null, HttpStatusCode.OK);

        await ClassifyAsync(handler, new SynchronousProgress(messages.Add));

        Assert.Equal(
            ["Ollama antwortet mit 500, neuer Versuch in 0 s …", "Verbindung zu Ollama fehlgeschlagen, neuer Versuch in 0 s …"],
            messages);
    }

    [Fact]
    public async Task WhenUserCancelsDuringThePauseThenNoFurtherRequestIsSent()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new SequenceHandler(GenerateAnswer, HttpStatusCode.InternalServerError);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ClassifyAsync(
            handler,
            new SynchronousProgress(_ => cancellation.Cancel()),
            [TimeSpan.FromHours(1)],
            cancellation.Token));

        Assert.Equal(1, handler.CallCount);
    }
}
