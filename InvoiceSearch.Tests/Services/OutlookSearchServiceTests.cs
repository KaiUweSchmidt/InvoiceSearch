using System.IO;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class OutlookSearchServiceTests
{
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
}
