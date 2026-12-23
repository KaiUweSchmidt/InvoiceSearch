using System.IO;
using InvoiceSearch.Models;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class ExportWorkflowTests : WorkflowFixture
{
    [Fact]
    public void WhenInvoiceDateIsImplausibleThenInvoiceGoesToReviewDirectory()
    {
        var id = AddAccount().Id;
        Cache.SaveCachedDocument(Document(id, 1) with { InvoiceDate = "2026-09-01" });
        Cache.SaveCachedDocument(Document(id, 2));
        var workflow = new ExportWorkflow(Cache);

        workflow.Run(TempDirectory);

        Assert.Equal(2, workflow.Exported);
        Assert.Equal(1u, Assert.Single(workflow.ForReview).Uid);
        Assert.Single(Directory.GetFiles(Path.Combine(TempDirectory, AttachmentFileService.ReviewDirectory)));
        Assert.Single(Directory.GetFiles(Path.Combine(TempDirectory, "2026", "01 Januar")));
        Assert.False(Directory.Exists(Path.Combine(TempDirectory, "2026", "09 September")));
        Assert.All(Cache.GetAllCachedResults(), r => Assert.NotNull(r.ExportedDate));
    }

    [Fact]
    public void WhenImplausibleInvoiceIsExportedTwiceThenItIsNotExportedAgain()
    {
        Cache.SaveCachedDocument(Document(AddAccount().Id, 1) with { InvoiceDate = "2026-09-01" });
        new ExportWorkflow(Cache).Run(TempDirectory);

        var second = new ExportWorkflow(Cache);
        second.Run(TempDirectory);

        Assert.Equal(0, second.Exported);
        Assert.Empty(second.ForReview);
        Assert.Single(Directory.GetFiles(TempDirectory, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void WhenCopyOfImplausibleInvoiceIsOpenThenItIsOnlyMarkedAndNotListedForReview()
    {
        byte[] data = [9, 8, 7];
        Cache.SaveCachedDocument(Document(AddAccount("A").Id, 1, data: data) with { InvoiceDate = "2026-09-01" });
        Cache.SaveCachedDocument(Document(AddAccount("B").Id, 5, data: data) with { InvoiceDate = "2026-09-01" });
        var workflow = new ExportWorkflow(Cache);

        workflow.Run(TempDirectory);

        Assert.Equal(1, workflow.Exported);
        Assert.Equal(1, workflow.Duplicates);
        Assert.Single(workflow.ForReview);
        Assert.Single(Directory.GetFiles(TempDirectory, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void WhenInvoicesAreOpenThenOnlyTheyAreExportedAndMarked()
    {
        var id = AddAccount().Id;
        Cache.SaveCachedDocument(Document(id, 1));
        Cache.SaveCachedDocument(Document(id, 2, isInvoice: false));
        Cache.SaveCachedDocument(Document(id, 3));
        Cache.SetExcluded(id, "INBOX", 3, "rechnung.pdf", true);
        var workflow = new ExportWorkflow(Cache);
        var reported = new List<InvoiceSearchResult>();
        workflow.DocumentExported += reported.Add;

        workflow.Run(TempDirectory);

        Assert.Equal(1, workflow.Exported);
        Assert.NotNull(Assert.Single(reported).ExportedDate);
        Assert.Single(Directory.GetFiles(Path.Combine(TempDirectory, "2026", "01 Januar")));
        Assert.Equal([1u], Cache.GetAllCachedResults().Where(r => r.ExportedDate.HasValue).Select(r => r.Uid));
    }

    [Fact]
    public void WhenExportRunsTwiceThenNothingIsExportedAgain()
    {
        Cache.SaveCachedDocument(Document(AddAccount().Id, 1));
        new ExportWorkflow(Cache).Run(TempDirectory);

        var second = new ExportWorkflow(Cache);
        second.Run(TempDirectory);

        Assert.Equal(0, second.Exported);
        Assert.Single(Directory.GetFiles(TempDirectory, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void WhenTargetCannotBeWrittenThenInvoiceStaysOpen()
    {
        Cache.SaveCachedDocument(Document(AddAccount().Id, 1));
        Directory.CreateDirectory(TempDirectory);
        var file = Path.Combine(TempDirectory, "datei");
        File.WriteAllText(file, "");
        var workflow = new ExportWorkflow(Cache);

        workflow.Run(file);

        Assert.StartsWith("rechnung.pdf: ", Assert.Single(workflow.Failures));
        Assert.Null(Assert.Single(Cache.GetAllCachedResults()).ExportedDate);
    }

    [Fact]
    public void WhenSameAttachmentIsInTwoAccountsThenItIsExportedOnceAndBothAreMarked()
    {
        byte[] data = [9, 8, 7];
        Cache.SaveCachedDocument(Document(AddAccount("A").Id, 1, data: data));
        Cache.SaveCachedDocument(Document(AddAccount("B").Id, 5, data: data));
        var workflow = new ExportWorkflow(Cache);

        workflow.Run(TempDirectory);

        Assert.Equal(1, workflow.Exported);
        Assert.Equal(1, workflow.Duplicates);
        Assert.Single(Directory.GetFiles(TempDirectory, "*", SearchOption.AllDirectories));
        var dates = Cache.GetAllCachedResults().Select(r => r.ExportedDate).ToList();
        Assert.Equal(2, dates.Count);
        Assert.All(dates, d => Assert.NotNull(d));
        Assert.Single(dates.Distinct());
    }

    [Fact]
    public void WhenCopyFromOtherAccountArrivesAfterExportThenLaterRunDoesNotExportIt()
    {
        byte[] data = [9, 8, 7];
        Cache.SaveCachedDocument(Document(AddAccount("A").Id, 1, data: data));
        new ExportWorkflow(Cache).Run(TempDirectory);
        var firstExport = Assert.Single(Cache.GetAllCachedResults()).ExportedDate;

        Cache.SaveCachedDocument(Document(AddAccount("B").Id, 5, data: data));
        var second = new ExportWorkflow(Cache);
        second.Run(TempDirectory);

        Assert.Equal(0, second.Exported);
        Assert.Single(Directory.GetFiles(TempDirectory, "*", SearchOption.AllDirectories));
        Assert.All(Cache.GetAllCachedResults(), r => Assert.Equal(firstExport, r.ExportedDate));
    }

    [Fact]
    public void WhenCopyCachedBeforeDuplicateDetectionIsOpenThenItIsOnlyMarkedWithDateOfExportedCopy()
    {
        byte[] data = [9, 8, 7];
        var a = AddAccount("A").Id;
        Cache.SaveCachedDocument(Document(a, 1, data: data));
        Cache.SaveCachedDocument(Document(AddAccount("B").Id, 5, data: data));
        using (var cmd = Connection.CreateCommand())
        {
            // An older version exported only this copy.
            cmd.CommandText = "UPDATE CachedDocuments SET ExportedDate = '2026-02-01T08:00:00.0000000' WHERE AccountId = @a";
            cmd.Parameters.AddWithValue("@a", a);
            cmd.ExecuteNonQuery();
        }
        var workflow = new ExportWorkflow(Cache);
        var reported = new List<InvoiceSearchResult>();
        workflow.DocumentExported += reported.Add;

        workflow.Run(TempDirectory);

        Assert.Equal(0, workflow.Exported);
        Assert.Equal(1, workflow.Duplicates);
        Assert.False(Directory.Exists(TempDirectory));
        var expected = new DateTime(2026, 2, 1, 8, 0, 0);
        Assert.Equal(expected, Assert.Single(reported).ExportedDate);
        Assert.All(Cache.GetAllCachedResults(), r => Assert.Equal(expected, r.ExportedDate));
    }

    [Fact]
    public void WhenContentIsMissingThenInvoiceIsCountedButNotMarked()
    {
        Cache.SaveCachedDocument(Document(AddAccount().Id, 1) with { AttachmentData = [] });
        var workflow = new ExportWorkflow(Cache);

        workflow.Run(TempDirectory);

        Assert.Equal(1, workflow.WithoutContent);
        Assert.Empty(workflow.Failures);
        Assert.Null(Assert.Single(Cache.GetAllCachedResults()).ExportedDate);
    }
}
