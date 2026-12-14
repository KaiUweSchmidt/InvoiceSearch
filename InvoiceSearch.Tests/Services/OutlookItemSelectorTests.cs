using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class OutlookItemSelectorTests
{
    private static OutlookItemRow Row(string entryId, int day, string messageClass = "IPM.Note") =>
        new(entryId, new DateTime(2026, 1, day, 10, 0, 0), "Betreff", "Absender", messageClass);

    private static Dictionary<string, uint> Known(params (string EntryId, uint Uid)[] items) =>
        items.ToDictionary(i => i.EntryId, i => i.Uid);

    [Fact]
    public void WhenNothingIsKnownThenAllMailsGetNumbersInReceivedOrder()
    {
        var selection = OutlookItemSelector.Select([Row("C", 3), Row("A", 1), Row("B", 2)], Known(), null);

        Assert.Equal(["A", "B", "C"], selection.Items.Select(i => i.Row.EntryId));
        Assert.Equal([1u, 2u, 3u], selection.Items.Select(i => i.Uid));
        Assert.Equal(3, selection.NewAssignments.Count);
    }

    [Fact]
    public void WhenItemsAreCompletedThenOnlyNewItemsAreProcessed()
    {
        var selection = OutlookItemSelector.Select(
            [Row("A", 1), Row("B", 2), Row("C", 3)], Known(("A", 1), ("B", 2)), lastCompletedUid: 2);

        var item = Assert.Single(selection.Items);
        Assert.Equal("C", item.Row.EntryId);
        Assert.Equal(3u, item.Uid);
        Assert.Equal([new KeyValuePair<string, uint>("C", 3)], selection.NewAssignments);
    }

    [Fact]
    public void WhenKnownItemIsAboveLastCompletedThenItIsProcessedAgainWithItsNumber()
    {
        // Numbered in an earlier search that was aborted (e.g. Ollama outage) before the item was completed.
        var selection = OutlookItemSelector.Select(
            [Row("A", 1), Row("B", 2)], Known(("A", 1), ("B", 2)), lastCompletedUid: 1);

        var item = Assert.Single(selection.Items);
        Assert.Equal(("B", 2u), (item.Row.EntryId, item.Uid));
        Assert.Empty(selection.NewAssignments);
    }

    [Fact]
    public void WhenOldMailIsMovedIntoTheFolderThenItIsFoundDespiteItsOldDate()
    {
        var selection = OutlookItemSelector.Select(
            [Row("A", 20), Row("OLD", 1)], Known(("A", 1)), lastCompletedUid: 1);

        var item = Assert.Single(selection.Items);
        Assert.Equal(("OLD", 2u), (item.Row.EntryId, item.Uid));
    }

    [Fact]
    public void WhenNumbersWereAssignedBeyondLastCompletedThenNewNumbersDoNotCollide()
    {
        var selection = OutlookItemSelector.Select(
            [Row("A", 1), Row("B", 2), Row("C", 3)], Known(("A", 1), ("B", 5)), lastCompletedUid: 1);

        Assert.Equal([("B", 5u), ("C", 6u)], selection.Items.Select(i => (i.Row.EntryId, i.Uid)));
    }

    [Theory]
    [InlineData("IPM.Appointment")]
    [InlineData("IPM.Schedule.Meeting.Request")]
    [InlineData("REPORT.IPM.Note.NDR")]
    [InlineData("IPM.Contact")]
    [InlineData("")]
    public void WhenItemIsNoMailThenItIsSkipped(string messageClass)
    {
        var selection = OutlookItemSelector.Select([Row("A", 1, messageClass)], Known(), null);

        Assert.Empty(selection.Items);
        Assert.Empty(selection.NewAssignments);
    }

    [Theory]
    [InlineData("IPM.Note")]
    [InlineData("ipm.note")]
    [InlineData("IPM.Note.SMIME")]
    [InlineData("IPM.Note.SMIME.MultipartSigned")]
    public void WhenItemIsMailThenItIsProcessed(string messageClass)
    {
        var selection = OutlookItemSelector.Select([Row("A", 1, messageClass)], Known(), null);

        Assert.Single(selection.Items);
    }

    [Fact]
    public void WhenTableListsAnItemTwiceThenItIsNumberedOnce()
    {
        var selection = OutlookItemSelector.Select([Row("A", 1), Row("A", 1)], Known(), null);

        Assert.Single(selection.Items);
        Assert.Single(selection.NewAssignments);
    }

    [Fact]
    public void WhenEntryIdIsEmptyThenItemIsSkipped()
    {
        var selection = OutlookItemSelector.Select([Row("", 1)], Known(), null);

        Assert.Empty(selection.Items);
    }
}
