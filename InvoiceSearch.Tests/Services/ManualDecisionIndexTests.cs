using System.Net.Http;
using InvoiceSearch.Models;
using InvoiceSearch.Services;
using MimeKit;

namespace InvoiceSearch.Tests.Services;

public class ManualDecisionIndexTests : WorkflowFixture
{
    /// <summary>
    /// Vectors made up for the tests: texts starting with "Gehalt" point in one direction, all others in another.
    /// </summary>
    private sealed class FakeEmbedder(string model = "bge-m3") : ITextEmbedder
    {
        public List<string> Texts { get; } = [];

        public bool Unavailable { get; init; }

        public string Model => model;

        public Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken)
        {
            if (Unavailable)
                throw new HttpRequestException("model \"bge-m3\" not found");

            Texts.Add(text);
            return Task.FromResult(text.StartsWith("Gehalt", StringComparison.Ordinal) ? new[] { 1f, 0.1f } : new[] { 0f, 1f });
        }
    }

    private sealed class RecordingClassifier(Func<ClassificationInput, InvoiceAnalysis?> analyze) : IInvoiceClassifier
    {
        public List<ClassificationInput> Inputs { get; } = [];

        public Task<InvoiceAnalysis?> AnalyzeDocumentAsync(
            ClassificationInput input, IReadOnlyList<ClassificationRule>? customRules, CancellationToken cancellationToken)
        {
            Inputs.Add(input);
            return Task.FromResult(analyze(input));
        }
    }

    private static readonly InvoiceAnalysis s_invoice = new(true, 10m, "2026-01-15", "Firma");

    private void StoreManualNonInvoice(int accountId, uint uid = 1, string text = "Gehaltsnachweis Januar")
        => Cache.SaveCachedDocument(Document(accountId, uid, isInvoice: false, name: "lohn-januar.pdf") with
        {
            DocumentText = text,
            ClassifiedManually = true
        });

    [Fact]
    public void WhenVectorsPointTheSameWayThenCosineSimilarityIsOne()
    {
        Assert.Equal(1, ManualDecisionIndex.CosineSimilarity([1f, 2f], [2f, 4f]), 6);
        Assert.Equal(0, ManualDecisionIndex.CosineSimilarity([1f, 0f], [0f, 3f]), 6);
        Assert.Equal(0, ManualDecisionIndex.CosineSimilarity([1f, 0f], [1f, 0f, 0f]));
    }

    [Fact]
    public async Task WhenManualDecisionHasNoEmbeddingThenLoadComputesAndStoresIt()
    {
        var account = AddAccount();
        StoreManualNonInvoice(account.Id);
        var embedder = new FakeEmbedder();

        var index = await ManualDecisionIndex.LoadAsync(Cache, embedder, null, default);

        Assert.Equal(1, index.DecisionCount);
        Assert.Equal(["Gehaltsnachweis Januar"], embedder.Texts);
        Assert.Equal("bge-m3", Cache.GetEmbedding(account.Id, "INBOX", 1, "lohn-januar.pdf")!.Model);
    }

    [Fact]
    public async Task WhenManualDecisionHasEmbeddingOfTheModelThenLoadDoesNotComputeIt()
    {
        var account = AddAccount();
        StoreManualNonInvoice(account.Id);
        Cache.UpdateEmbedding(account.Id, "INBOX", 1, "lohn-januar.pdf", new DocumentEmbedding("bge-m3", [1f, 0f]));
        var embedder = new FakeEmbedder();

        await ManualDecisionIndex.LoadAsync(Cache, embedder, null, default);

        Assert.Empty(embedder.Texts);
    }

    [Fact]
    public async Task WhenManualDecisionHasEmbeddingOfAnotherModelThenLoadComputesItAgain()
    {
        var account = AddAccount();
        StoreManualNonInvoice(account.Id);
        Cache.UpdateEmbedding(account.Id, "INBOX", 1, "lohn-januar.pdf", new DocumentEmbedding("altes-modell", [1f, 0f, 0f]));

        await ManualDecisionIndex.LoadAsync(Cache, new FakeEmbedder(), null, default);

        Assert.Equal("bge-m3", Cache.GetEmbedding(account.Id, "INBOX", 1, "lohn-januar.pdf")!.Model);
    }

    [Fact]
    public async Task WhenEmbeddingIsAboveThresholdThenMostSimilarManualDecisionIsFound()
    {
        var account = AddAccount();
        StoreManualNonInvoice(account.Id);
        var index = await ManualDecisionIndex.LoadAsync(Cache, new FakeEmbedder(), null, default);

        var similar = index.FindSimilar([1f, 0.12f], contentHash: null);

        Assert.NotNull(similar);
        Assert.False(similar.IsInvoice);
        Assert.Equal("lohn-januar.pdf", similar.AttachmentName);
        Assert.Equal(100, similar.Percent);
        Assert.Equal("Ähnlich wie \"lohn-januar.pdf\" (manuell, 100 %)", similar.LabelFor(isInvoice: false));
        Assert.Equal("Abweichend von \"lohn-januar.pdf\" (manuell, 100 %)", similar.LabelFor(isInvoice: true));
    }

    [Fact]
    public async Task WhenEmbeddingIsBelowThresholdThenNoManualDecisionIsFound()
    {
        var account = AddAccount();
        StoreManualNonInvoice(account.Id);
        var index = await ManualDecisionIndex.LoadAsync(Cache, new FakeEmbedder(), null, default);

        // Cosine similarity 0.77 to (1, 0.1).
        Assert.Null(index.FindSimilar([1f, 1f], contentHash: null));
    }

    [Fact]
    public async Task WhenDocumentIsACopyOfTheManualDecisionThenItIsNotItsOwnExample()
    {
        var account = AddAccount();
        StoreManualNonInvoice(account.Id);
        var index = await ManualDecisionIndex.LoadAsync(Cache, new FakeEmbedder(), null, default);

        Assert.Null(index.FindSimilar([1f, 0.1f], CachedDocument.ComputeContentHash([1, 2, 3, 1])));
    }

    [Fact]
    public async Task WhenEmbeddingModelIsUnavailableThenIndexIsMarkedAndReportsItOnce()
    {
        var account = AddAccount();
        StoreManualNonInvoice(account.Id);
        var messages = new List<string>();
        var progress = new SynchronousProgress(messages.Add);

        var index = await ManualDecisionIndex.LoadAsync(Cache, new FakeEmbedder { Unavailable = true }, progress, default);
        var embedding = await index.EmbedAsync("Gehaltsnachweis Februar", default);

        Assert.True(index.IsUnavailable);
        Assert.Null(embedding);
        Assert.Single(messages, m => m == ManualDecisionIndex.UnavailableMessage("bge-m3"));
    }

    [Fact]
    public async Task WhenNewAttachmentResemblesManualDecisionThenClassifierGetsItAndDocumentKeepsEmbedding()
    {
        var account = AddAccount();
        StoreManualNonInvoice(account.Id);
        var index = await ManualDecisionIndex.LoadAsync(Cache, new FakeEmbedder(), null, default);
        var classifier = new RecordingClassifier(_ => s_invoice);
        var processor = new MailProcessor(classifier, rules: null, manualDecisions: index);
        var mail = new MailToProcess(9, "Neuer Arbeitgeber <hr@example.com>", "Unterlagen", new DateTime(2026, 2, 1),
            [new AttachmentSource("februar.txt", _ => Task.FromResult<MimePart?>(new TextPart("plain") { Text = "Gehaltsnachweis Februar" }))]);

        var documents = new List<CachedDocument>();
        await foreach (var document in processor.ProcessAsync(account.Id, [mail]))
            documents.Add(document);

        Assert.Equal("lohn-januar.pdf", Assert.Single(classifier.Inputs).SimilarDecision!.AttachmentName);
        var stored = Assert.Single(documents);
        Assert.Equal("bge-m3", stored.EmbeddingModel);
        Assert.Equal([1f, 0.1f], stored.Embedding!);
    }

    [Fact]
    public async Task WhenNoManualDecisionResemblesAttachmentThenClassifierGetsNoExample()
    {
        var account = AddAccount();
        StoreManualNonInvoice(account.Id);
        var index = await ManualDecisionIndex.LoadAsync(Cache, new FakeEmbedder(), null, default);
        var classifier = new RecordingClassifier(_ => s_invoice);
        var processor = new MailProcessor(classifier, rules: null, manualDecisions: index);
        var mail = new MailToProcess(9, "Stadtwerke", "Rechnung", new DateTime(2026, 2, 1),
            [new AttachmentSource("rechnung.txt", _ => Task.FromResult<MimePart?>(new TextPart("plain") { Text = "Rechnung Strom" }))]);

        await foreach (var _ in processor.ProcessAsync(account.Id, [mail]))
        {
        }

        Assert.Null(Assert.Single(classifier.Inputs).SimilarDecision);
    }

    [Fact]
    public async Task WhenReclassifyingDocumentWithoutEmbeddingThenItIsComputedStoredAndCompared()
    {
        var account = AddAccount();
        StoreManualNonInvoice(account.Id);
        Cache.SaveCachedDocument(Document(account.Id, 2, name: "februar.pdf") with { DocumentText = "Gehaltsnachweis Februar" });
        var classifier = new RecordingClassifier(_ => s_invoice);
        var workflow = new ReclassificationWorkflow(Cache, classifier, new FakeEmbedder());

        await workflow.RunAsync([]);

        Assert.Equal("lohn-januar.pdf", Assert.Single(classifier.Inputs).SimilarDecision!.AttachmentName);
        Assert.Equal([1f, 0.1f], Cache.GetEmbedding(account.Id, "INBOX", 2, "februar.pdf")!.Vector);
        Assert.False(workflow.SimilarityUnavailable);
    }

    [Fact]
    public async Task WhenReclassifyingDocumentWithStoredEmbeddingThenItIsNotComputedAgain()
    {
        var account = AddAccount();
        StoreManualNonInvoice(account.Id);
        Cache.SaveCachedDocument(Document(account.Id, 2, name: "februar.pdf") with
        {
            DocumentText = "Gehaltsnachweis Februar",
            Embedding = [1f, 0.1f],
            EmbeddingModel = "bge-m3"
        });
        var embedder = new FakeEmbedder();

        await new ReclassificationWorkflow(Cache, new RecordingClassifier(_ => s_invoice), embedder).RunAsync([]);

        Assert.Equal(["Gehaltsnachweis Januar"], embedder.Texts);
    }

    [Fact]
    public async Task WhenEmbeddingModelIsUnavailableThenReclassificationRunsAsBefore()
    {
        var account = AddAccount();
        StoreManualNonInvoice(account.Id);
        Cache.SaveCachedDocument(Document(account.Id, 2, name: "februar.pdf") with { DocumentText = "Gehaltsnachweis Februar" });
        var classifier = new RecordingClassifier(_ => s_invoice);
        var workflow = new ReclassificationWorkflow(Cache, classifier, new FakeEmbedder { Unavailable = true });

        await workflow.RunAsync([]);

        Assert.Equal(1, workflow.Updated);
        Assert.Null(Assert.Single(classifier.Inputs).SimilarDecision);
        Assert.True(workflow.SimilarityUnavailable);
        Assert.Null(Cache.GetEmbedding(account.Id, "INBOX", 2, "februar.pdf"));
    }

    [Fact]
    public async Task WhenSearchingWithEmbeddingModelUnavailableThenSearchRunsAsBefore()
    {
        var account = AddAccount();
        var workflow = new SearchWorkflow(Accounts, Cache, new RecordingClassifier(_ => s_invoice),
            _ => new FakeSession(["INBOX"], () => new FakeSearch(Document(account.Id, 3))),
            new FakeEmbedder { Unavailable = true });
        StoreManualNonInvoice(account.Id);

        await workflow.RunAsync([account], []);

        Assert.Equal(1, workflow.InvoicesFound);
        Assert.True(workflow.SimilarityUnavailable);
    }
}
