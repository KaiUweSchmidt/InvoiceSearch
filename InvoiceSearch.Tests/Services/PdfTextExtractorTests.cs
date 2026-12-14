using System.IO;
using InvoiceSearch.Services;
using UglyToad.PdfPig.Core;

namespace InvoiceSearch.Tests.Services;

public class PdfTextExtractorTests
{
    private static byte[] ReadSample()
        => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "rechnung-4711.pdf"));

    [Fact]
    public void WhenExtractTextCalledWithNullThenThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => PdfTextExtractor.ExtractText(null!));
    }

    [Fact]
    public void WhenPdfHasTextThenTextIsExtracted()
    {
        var text = PdfTextExtractor.ExtractText(ReadSample());

        Assert.Contains("Rechnung Nr. 4711", text);
        Assert.Contains("123,45 EUR", text);
    }

    [Fact]
    public void WhenBytesAreNoPdfThenPdfDocumentFormatExceptionIsThrown()
    {
        Assert.Throws<PdfDocumentFormatException>(() => PdfTextExtractor.ExtractText("kein PDF"u8.ToArray()));
    }

    [Fact]
    public void WhenPdfIsTruncatedThenExtractionThrows()
    {
        var data = ReadSample();

        Assert.ThrowsAny<Exception>(() => PdfTextExtractor.ExtractText(data[..(data.Length / 3)]));
    }

    [Fact]
    public void WhenDataIsEmptyThenExtractionThrows()
    {
        Assert.ThrowsAny<Exception>(() => PdfTextExtractor.ExtractText([]));
    }
}