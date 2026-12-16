using InvoiceSearch.Models;
using InvoiceSearch.Services;
using MailKit;

namespace InvoiceSearch.Tests.Services;

public class SearchWorkflowTests : WorkflowFixture
{
    private static readonly FakeClassifier Classifier = new(() => null);

    private SearchWorkflow Workflow(FakeSearch search, params string[] folders) =>
        new(Accounts, Cache, Classifier, _ => new FakeSession(folders.Length == 0 ? ["INBOX"] : folders, () => search));

    [Fact]
    public async Task WhenDocumentsAreFoundThenTheyAreStoredReportedAndStateAdvances()
    {
        var account = AddAccount();
        var workflow = Workflow(new FakeSearch(Document(account.Id, 1), Document(account.Id, 2, isInvoice: false))
        {
            LastProcessedUid = 2, UidValidity = 7, UncheckedAttachments = 1, PdfsWithoutText = 3
        });
        var reported = new List<uint>();
        workflow.DocumentStored += d => reported.Add(d.Uid);

        await workflow.RunAsync([account], []);

        Assert.Equal([1u, 2u], reported);
        Assert.Equal(2, Cache.GetAllCachedResults().Count);
        Assert.Equal(1, workflow.InvoicesFound);
        Assert.Equal(1, workflow.UncheckedAttachments);
        Assert.Equal(3, workflow.PdfsWithoutText);
        Assert.Equal(2u, Accounts.GetLastSearchedUid(account.Id, "INBOX"));
        Assert.Equal(7u, Accounts.GetUidValidity(account.Id, "INBOX"));
    }

    [Fact]
    public async Task WhenUidValidityChangedThenOldDocumentsAreRemovedButNewOnesKept()
    {
        var account = AddAccount();
        Cache.SaveCachedDocument(Document(account.Id, 99));
        var workflow = Workflow(new FakeSearch(Document(account.Id, 1), Document(account.Id, 2)) { UidValidityChanged = true, UidValidity = 8 });
        var invalidated = new List<string>();
        workflow.FolderInvalidated += (_, folder) => invalidated.Add(folder);

        await workflow.RunAsync([account], []);

        Assert.Equal([1u, 2u], Cache.GetAllCachedResults().Select(r => r.Uid).Order());
        Assert.Equal(["INBOX"], invalidated);
        Assert.Equal(0u, Accounts.GetLastSearchedUid(account.Id, "INBOX"));
    }

    [Fact]
    public async Task WhenFolderIsMissingThenOtherFoldersAreStillSearched()
    {
        var account = AddAccount();
        var searches = new Queue<FakeSearch>(
        [
            new FakeSearch { Failure = new FolderNotFoundException("Weg") },
            new FakeSearch(Document(account.Id, 1)) { LastProcessedUid = 1 }
        ]);
        var workflow = new SearchWorkflow(Accounts, Cache, Classifier, _ => new FakeSession(["Weg", "INBOX"], searches.Dequeue));

        await workflow.RunAsync([account], []);

        Assert.Equal(["Test: Weg"], workflow.MissingFolders);
        Assert.Single(Cache.GetAllCachedResults());
    }

    [Fact]
    public async Task WhenClassifierFailsThenCompletedEmailsCountAndSessionIsClosed()
    {
        var account = AddAccount();
        var search = new FakeSearch(Document(account.Id, 4))
        {
            LastProcessedUid = 4, Failure = new ClassifierUnavailableException(new TimeoutException())
        };
        var session = new FakeSession(["INBOX"], () => search);
        var workflow = new SearchWorkflow(Accounts, Cache, Classifier, _ => session);

        await Assert.ThrowsAsync<ClassifierUnavailableException>(() => workflow.RunAsync([account], []));

        Assert.Equal(4u, Accounts.GetLastSearchedUid(account.Id, "INBOX"));
        Assert.Equal(1, workflow.InvoicesFound);
        Assert.True(session.IsDisposed);
    }

    [Fact]
    public async Task WhenEmailsWereMovedThenRelocationsAreReported()
    {
        var account = AddAccount();
        var relocation = new OutlookRelocation("A", 1, "B", 2);
        var workflow = Workflow(new FakeSearch { Relocations = [relocation] });
        IReadOnlyList<OutlookRelocation>? reported = null;
        workflow.DocumentsRelocated += (_, relocations) => reported = relocations;

        await workflow.RunAsync([account], []);

        Assert.Equal([relocation], reported);
    }
}
