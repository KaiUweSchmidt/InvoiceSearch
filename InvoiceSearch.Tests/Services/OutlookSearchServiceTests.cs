using System.IO;
using InvoiceSearch.Data;
using InvoiceSearch.Models;
using InvoiceSearch.Services;
using Microsoft.Data.Sqlite;

namespace InvoiceSearch.Tests.Services;

public class OutlookSearchServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AccountRepository _accounts;
    private readonly DocumentCacheRepository _cache;
    private readonly int _accountId;

    public OutlookSearchServiceTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _accounts = new AccountRepository(_connection);
        _cache = new DocumentCacheRepository(_connection);
        _accounts.Add(new EmailAccount { Type = AccountType.Outlook, OutlookProfile = "o365" });
        _accountId = _accounts.GetAll()[0].Id;
    }

    public void Dispose()
    {
        _cache.Dispose();
        _accounts.Dispose();
        _connection.Dispose();
    }

    private static OutlookItemToProcess Item(string entryId, uint uid, string messageId) =>
        new(new OutlookItemRow(entryId, new DateTime(2026, 1, 20), "Rechnung", "Stadtwerke", "IPM.Note", messageId), uid);

    private void ProcessedInInbox(string entryId, uint uid, string messageId)
    {
        _accounts.AddOutlookItemUids(_accountId, "Posteingang", [new(entryId, uid)]);
        _accounts.SetOutlookItemMessageIds(_accountId, "Posteingang", [new(entryId, messageId)]);
        _accounts.SetLastSearchedUid(_accountId, "Posteingang", uid);
    }

    [Fact]
    public void WhenOutlookAttachmentIsWrappedThenProcessingSeesTheSameBytes()
    {
        byte[] data = [0x25, 0x50, 0x44, 0x46, 0x00, 0xFF];

        var part = OutlookSearchService.ToMimePart(data);

        Assert.NotNull(part);
        Assert.NotNull(part.Content);
        using var stream = new MemoryStream();
        part.Content.DecodeTo(stream);
        Assert.Equal(data, stream.ToArray());
        Assert.Null(part.ContentType.Charset);
    }

    [Fact]
    public void WhenOutlookAttachmentCouldNotBeReadThenNoPartIsReturned()
    {
        Assert.Null(OutlookSearchService.ToMimePart(null));
    }

    [Fact]
    public void WhenMovedEmailWasProcessedThenDocumentsMoveWithClassificationAndExportDate()
    {
        ProcessedInInbox("AAA", 3, "<m1@example.com>");
        _cache.SaveCachedDocument(new CachedDocument
        {
            AccountId = _accountId, Folder = "Posteingang", Uid = 3, AttachmentName = "Rechnung.pdf", IsInvoice = true
        });
        var exported = new DateTime(2026, 2, 1, 10, 0, 0);
        _cache.SetExportedDate(_accountId, "Posteingang", 3, "Rechnung.pdf", exported);

        var skip = OutlookSearchService.TakeOverProcessedCopy(
            _accounts, _cache, _accountId, "Archiv", Item("BBB", 1, "<m1@example.com>"), out var relocation);

        Assert.True(skip);
        Assert.Equal(new OutlookRelocation("Posteingang", 3, "Archiv", 1), relocation);
        var document = Assert.Single(_cache.GetAllCachedResults());
        Assert.Equal("Archiv", document.Folder);
        Assert.Equal(1u, document.Uid);
        Assert.True(document.IsInvoice);
        Assert.Equal(exported, document.ExportedDate);
    }

    [Fact]
    public void WhenProcessedCopyHasNoDocumentsThenEmailIsSkippedWithoutRelocation()
    {
        ProcessedInInbox("AAA", 3, "<m1@example.com>");

        var skip = OutlookSearchService.TakeOverProcessedCopy(
            _accounts, _cache, _accountId, "Archiv", Item("BBB", 1, "<m1@example.com>"), out var relocation);

        Assert.True(skip);
        Assert.Null(relocation);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<anders@example.com>")]
    public void WhenNoProcessedCopyExistsThenEmailIsProcessed(string messageId)
    {
        ProcessedInInbox("AAA", 3, "<m1@example.com>");

        var skip = OutlookSearchService.TakeOverProcessedCopy(
            _accounts, _cache, _accountId, "Archiv", Item("BBB", 1, messageId), out var relocation);

        Assert.False(skip);
        Assert.Null(relocation);
    }
}
