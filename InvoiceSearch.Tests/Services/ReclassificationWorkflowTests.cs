using InvoiceSearch.Models;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class ReclassificationWorkflowTests : WorkflowFixture
{
    [Fact]
    public async Task WhenDocumentsAreReclassifiedThenManualOnesStayAndOutcomesAreCounted()
    {
        var id = AddAccount().Id;
        Cache.SaveCachedDocument(Document(id, 1, isInvoice: false));
        Cache.SaveCachedDocument(Document(id, 2, isInvoice: false) with { DocumentText = "" });
        Cache.SaveCachedDocument(Document(id, 3, isInvoice: false));
        Cache.SetClassifiedManually(id, "INBOX", 3, "rechnung.pdf", false);
        var workflow = new ReclassificationWorkflow(Cache, new FakeClassifier(() => new InvoiceAnalysis(true, 1m, null, null)));
        var reported = new List<uint>();
        workflow.DocumentUpdated += d => reported.Add(d.Uid);

        await workflow.RunAsync([]);

        Assert.Equal([1u], reported);
        Assert.Equal(1, workflow.Updated);
        Assert.Equal(1, workflow.WithoutText);
        Assert.Equal([1u], Cache.GetAllCachedResults().Where(r => r.IsInvoice).Select(r => r.Uid));
    }

    [Fact]
    public async Task WhenDocumentIsClassifiedManuallyDuringTheRunThenManualDecisionWins()
    {
        var id = AddAccount().Id;
        Cache.SaveCachedDocument(Document(id, 1));
        var workflow = new ReclassificationWorkflow(Cache, new FakeClassifier(() =>
        {
            Cache.SetClassifiedManually(id, "INBOX", 1, "rechnung.pdf", false);
            return new InvoiceAnalysis(true, 1m, null, null);
        }));

        await workflow.RunAsync([]);

        Assert.Equal(0, workflow.Updated);
        Assert.False(Assert.Single(Cache.GetAllCachedResults()).IsInvoice);
    }

    [Fact]
    public async Task WhenAnswerIsUnusableThenDocumentIsCountedAsUnchecked()
    {
        Cache.SaveCachedDocument(Document(AddAccount().Id, 1));
        var workflow = new ReclassificationWorkflow(Cache, new FakeClassifier(() => null));

        await workflow.RunAsync([]);

        Assert.Equal(1, workflow.UncheckedDocuments);
    }

    [Fact]
    public async Task WhenDocumentIsReclassifiedAsNonInvoiceThenTheReasonIsReported()
    {
        Cache.SaveCachedDocument(Document(AddAccount().Id, 1));
        var workflow = new ReclassificationWorkflow(Cache,
            new FakeClassifier(() => new InvoiceAnalysis(false, null, null, null) { MatchedRule = "Werbung" }));
        var messages = new List<string>();

        await workflow.RunAsync([new ClassificationRule { Name = "Werbung", Pattern = "Newsletter" }], new SynchronousProgress(messages.Add));

        Assert.Contains("Anhang \"rechnung.pdf\" ist keine Rechnung laut Regel \"Werbung\".", messages);
    }
}
