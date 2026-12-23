using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class TextEmbeddingServiceTests
{
    private sealed class StubHandler(HttpStatusCode status, string answer) : HttpMessageHandler
    {
        public string? LastModel { get; private set; }
        public string? LastInput { get; private set; }
        public Uri? LastUri { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri;
            var root = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement;
            LastModel = root.GetProperty("model").GetString();
            LastInput = root.GetProperty("input").GetString();
            return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task WhenOllamaAnswersThenFirstEmbeddingIsReturned()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"model":"bge-m3","embeddings":[[0.25,-0.5,1.0]]}""");
        var service = new TextEmbeddingService(new HttpClient(handler));

        var vector = await service.EmbedAsync("Gehaltsnachweis", default);

        Assert.Equal([0.25f, -0.5f, 1f], vector);
        Assert.Equal("bge-m3", handler.LastModel);
        Assert.Equal("Gehaltsnachweis", handler.LastInput);
        Assert.Equal("/api/embed", handler.LastUri!.AbsolutePath);
    }

    [Fact]
    public async Task WhenTextIsLongerThanLimitThenOnlyItsStartIsEmbedded()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"embeddings":[[1.0]]}""");
        var service = new TextEmbeddingService(new HttpClient(handler));

        await service.EmbedAsync(new string('a', TextEmbeddingService.MaxEmbeddingTextLength + 10), default);

        Assert.Equal(TextEmbeddingService.MaxEmbeddingTextLength, handler.LastInput!.Length);
    }

    [Fact]
    public async Task WhenModelIsNotInstalledThenHttpRequestExceptionIsThrown()
    {
        var handler = new StubHandler(HttpStatusCode.NotFound, """{"error":"model \"bge-m3\" not found, try pulling it first"}""");
        var service = new TextEmbeddingService(new HttpClient(handler));

        await Assert.ThrowsAsync<HttpRequestException>(() => service.EmbedAsync("Text", default));
    }

    [Fact]
    public async Task WhenOllamaReturnsNoEmbeddingThenHttpRequestExceptionIsThrown()
    {
        var handler = new StubHandler(HttpStatusCode.OK, """{"embeddings":[]}""");
        var service = new TextEmbeddingService(new HttpClient(handler));

        await Assert.ThrowsAsync<HttpRequestException>(() => service.EmbedAsync("Text", default));
    }
}
