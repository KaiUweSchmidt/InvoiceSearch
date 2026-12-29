using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace InvoiceSearch.Services;

/// <summary>
/// Turns a document text into a vector whose cosine similarity to other vectors measures how alike the texts are.
/// </summary>
public interface ITextEmbedder
{
    /// <summary>Name of the embedding model; vectors of different models cannot be compared.</summary>
    string Model { get; }

    /// <summary>
    /// Throws if the model is unavailable (e.g. <see cref="HttpRequestException"/>, also for a model that is not
    /// installed, or a timeout).
    /// </summary>
    Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken);
}

/// <summary>
/// Computes embeddings with a local Ollama instance (<c>/api/embed</c>).
/// </summary>
public sealed class TextEmbeddingService : ITextEmbedder
{
    private static readonly HttpClient s_httpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(1)
    };

    private const string DefaultEndpoint = "http://localhost:11434/api/embed";
    public const string DefaultModel = "bge-m3";

    /// <summary>
    /// Characters of the document text that are embedded. bge-m3 reads up to 8,192 tokens; 8,000 characters stay well
    /// below that even for badly tokenizing tables, and the start of a document already shows its type.
    /// </summary>
    public const int MaxEmbeddingTextLength = 8_000;

    private readonly HttpClient _httpClient;
    private readonly string _endpoint;
    private readonly IReadOnlyList<TimeSpan> _retryDelays;
    private readonly IProgress<string>? _progress;

    /// <param name="progress">Receives a message before a failed request is repeated.</param>
    public TextEmbeddingService(
        string endpoint = DefaultEndpoint, string model = DefaultModel, IProgress<string>? progress = null)
        : this(s_httpClient, endpoint, model, progress: progress)
    {
    }

    /// <param name="retryDelays">Pauses before repeating a failed request; <c>null</c> for the defaults.</param>
    public TextEmbeddingService(
        HttpClient httpClient,
        string endpoint = DefaultEndpoint,
        string model = DefaultModel,
        IReadOnlyList<TimeSpan>? retryDelays = null,
        IProgress<string>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _endpoint = endpoint;
        Model = model;
        _retryDelays = retryDelays ?? OllamaRetry.DefaultDelays;
        _progress = progress;
    }

    public string Model { get; }

    public async Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);

        var request = new EmbedRequest(Model, Shorten(text));
        using var response = await OllamaRetry.SendAsync(
            () => _httpClient.PostAsJsonAsync(_endpoint, request, cancellationToken),
            _retryDelays, _progress, cancellationToken);
        response.EnsureSuccessStatusCode();

        var answer = await response.Content.ReadFromJsonAsync<EmbedResponse>(cancellationToken);
        return answer?.Embeddings is [{ Length: > 0 } first, ..]
            ? first
            : throw new HttpRequestException($"Ollama returned no embedding for model \"{Model}\".");
    }

    private static string Shorten(string text)
    {
        if (text.Length <= MaxEmbeddingTextLength)
            return text;

        var length = char.IsHighSurrogate(text[MaxEmbeddingTextLength - 1]) ? MaxEmbeddingTextLength - 1 : MaxEmbeddingTextLength;
        return text[..length];
    }

    private sealed record EmbedRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] string Input);

    private sealed record EmbedResponse(
        [property: JsonPropertyName("embeddings")] float[][]? Embeddings);
}
