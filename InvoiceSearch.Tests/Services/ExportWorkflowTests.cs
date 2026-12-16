using System.IO;
using InvoiceSearch.Models;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class ExportWorkflowTests : WorkflowFixture
{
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
