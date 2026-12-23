using System.Net.Http;
using InvoiceSearch.Data;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// A document classified by hand that strongly resembles the document being classified.
/// </summary>
public sealed record SimilarDecision(string AttachmentName, bool IsInvoice, double Similarity)
{
    /// <summary>
    /// Text for the column <c>Regel</c>, naming the example. A result that contradicts the example is marked, so that
    /// the user can find documents where the model did not follow the hint.
    /// </summary>
    public string LabelFor(bool isInvoice) => isInvoice == IsInvoice
        ? $"Ähnlich wie \"{AttachmentName}\" (manuell, {Percent} %)"
        : $"Abweichend von \"{AttachmentName}\" (manuell, {Percent} %)";

    public int Percent => (int)Math.Round(Similarity * 100);
}

/// <summary>
/// Compares documents with those classified by hand, using embeddings of their texts. Loaded once per run;
/// if the embedding model is unavailable, the run goes on without comparison (see <see cref="IsUnavailable"/>).
/// </summary>
public sealed class ManualDecisionIndex
{
    /// <summary>
    /// Minimum cosine similarity for a manual decision to be passed to the model as a hint. Determined on the
    /// reference data of issue #83 (bge-m3): hand-classified documents of the same kind scored 0.84 to 0.98 against
    /// each other, whereas no invoice that differs from all of them in kind scored above 0.71.
    /// </summary>
    public const double HintThreshold = 0.80;

    private readonly ITextEmbedder _embedder;
    private readonly List<(ManualDecision Decision, float[] Vector)> _decisions = [];
    private readonly IProgress<string>? _progress;

    private ManualDecisionIndex(ITextEmbedder embedder, IProgress<string>? progress)
    {
        _embedder = embedder;
        _progress = progress;
    }

    public string Model => _embedder.Model;

    /// <summary>The embedding model could not be used; documents were classified without comparison.</summary>
    public bool IsUnavailable { get; private set; }

    public int DecisionCount => _decisions.Count;

    public static string UnavailableMessage(string model)
        => $"Embedding-Modell \"{model}\" nicht verfügbar – manuelle Entscheidungen werden nicht auf ähnliche Dokumente übertragen.";

    /// <summary>
    /// Loads the manual decisions and computes the embeddings they lack or that belong to another model.
    /// </summary>
    public static async Task<ManualDecisionIndex> LoadAsync(
        DocumentCacheRepository cache,
        ITextEmbedder embedder,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(embedder);

        var index = new ManualDecisionIndex(embedder, progress);
        foreach (var decision in cache.GetManualDecisions())
        {
            var vector = decision.Embedding is { } stored && stored.Model == embedder.Model ? stored.Vector : null;
            if (vector is null)
            {
                progress?.Report($"Berechne Embedding der manuellen Entscheidung \"{decision.AttachmentName}\"...");
                vector = await index.EmbedAsync(decision.DocumentText, cancellationToken);
                if (vector is null)
                    return index;

                cache.UpdateEmbedding(decision.AccountId, decision.Folder, decision.Uid, decision.AttachmentName,
                    new DocumentEmbedding(embedder.Model, vector));
            }

            index._decisions.Add((decision, vector));
        }

        return index;
    }

    /// <summary>
    /// Returns the embedding of the text, or <c>null</c> if the text is empty or the model is unavailable.
    /// The first failure is reported and turns the comparison off for the rest of the run.
    /// </summary>
    public async Task<float[]?> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        if (IsUnavailable || string.IsNullOrWhiteSpace(text))
            return null;

        try
        {
            return await _embedder.EmbedAsync(text, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            IsUnavailable = true;
            _progress?.Report(UnavailableMessage(Model));
            return null;
        }
    }

    /// <summary>
    /// Returns the most similar manual decision at or above <see cref="HintThreshold"/>, or <c>null</c>.
    /// Copies of the same content are left out: their decision is taken over anyway.
    /// </summary>
    public SimilarDecision? FindSimilar(float[] embedding, string? contentHash)
    {
        ArgumentNullException.ThrowIfNull(embedding);

        (ManualDecision Decision, double Similarity)? best = null;
        foreach (var (decision, vector) in _decisions)
        {
            if (contentHash is not null && decision.ContentHash == contentHash)
                continue;

            var similarity = CosineSimilarity(embedding, vector);
            if (similarity >= HintThreshold && (best is null || similarity > best.Value.Similarity))
                best = (decision, similarity);
        }

        return best is { } found
            ? new SimilarDecision(found.Decision.AttachmentName, found.Decision.IsInvoice, found.Similarity)
            : null;
    }

    public static double CosineSimilarity(float[] a, float[] b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Length != b.Length)
            return 0;

        double dot = 0, normA = 0, normB = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }

        return normA == 0 || normB == 0 ? 0 : dot / Math.Sqrt(normA * normB);
    }
}
