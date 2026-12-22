using System.IO;
using System.Text;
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

    private static byte[] CiiBytes => Encoding.UTF8.GetBytes(EInvoiceReaderTests.CiiInvoice);

    [Fact]
    public void WhenPdfEmbedsCompressedFacturXThenXmlAndVisibleTextAreRead()
    {
        var pdf = EmbeddedFilePdf.Create("Rechnung 2026-4711", "factur-x.xml", CiiBytes);

        Assert.Equal(EInvoiceReaderTests.CiiInvoice, PdfTextExtractor.ExtractEmbeddedEInvoice(pdf));
        Assert.Contains("Rechnung 2026-4711", PdfTextExtractor.ExtractText(pdf));
    }

    [Theory]
    [InlineData("zugferd-invoice.xml")]
    [InlineData("ZUGFeRD-invoice.xml")]
    [InlineData("XRECHNUNG.XML")]
    [InlineData("Factur-X.xml")]
    public void WhenEmbeddedNameIsKnownInAnyCaseThenXmlIsRead(string name)
    {
        var pdf = EmbeddedFilePdf.Create("Rechnung", name, CiiBytes, compress: false);

        Assert.Equal(EInvoiceReaderTests.CiiInvoice, PdfTextExtractor.ExtractEmbeddedEInvoice(pdf));
    }

    [Fact]
    public void WhenEmbeddedXmlHasByteOrderMarkThenItIsRemoved()
    {
        var pdf = EmbeddedFilePdf.Create("Rechnung", "factur-x.xml", [.. Encoding.UTF8.GetPreamble(), .. CiiBytes]);

        Assert.Equal(EInvoiceReaderTests.CiiInvoice, PdfTextExtractor.ExtractEmbeddedEInvoice(pdf));
    }

    [Fact]
    public void WhenPdfEmbedsOtherFileThenNoEInvoiceIsReturned()
    {
        var pdf = EmbeddedFilePdf.Create("Rechnung", "anhang.xml", CiiBytes);

        Assert.Null(PdfTextExtractor.ExtractEmbeddedEInvoice(pdf));
    }

    [Fact]
    public void WhenPdfHasNoEmbeddedFilesThenNoEInvoiceIsReturned()
    {
        Assert.Null(PdfTextExtractor.ExtractEmbeddedEInvoice(ReadSample()));
    }

    [Fact]
    public void WhenEmbeddedFileExceedsLimitThenNoEInvoiceIsReturned()
    {
        var oversized = new byte[EInvoiceReader.MaxCharacters + 1];
        Array.Fill(oversized, (byte)' ');
        var pdf = EmbeddedFilePdf.Create("Rechnung", "factur-x.xml", oversized);

        Assert.Null(PdfTextExtractor.ExtractEmbeddedEInvoice(pdf));
    }

    [Fact]
    public void WhenPdfIsBrokenThenNoEInvoiceIsReturnedWithoutThrowing()
    {
        var pdf = EmbeddedFilePdf.Create("Rechnung", "factur-x.xml", CiiBytes);

        Assert.Null(PdfTextExtractor.ExtractEmbeddedEInvoice([]));
        Assert.Null(PdfTextExtractor.ExtractEmbeddedEInvoice("kein PDF"u8.ToArray()));
        Assert.Null(PdfTextExtractor.ExtractEmbeddedEInvoice(pdf[..(pdf.Length / 2)]));
    }

    [Fact]
    public void WhenEmbeddedStreamIsCorruptThenNoEInvoiceIsReadWithoutThrowing()
    {
        var pdf = EmbeddedFilePdf.Create("Rechnung", "factur-x.xml", CiiBytes);
        var compressed = EmbeddedFilePdf.Deflate(CiiBytes);
        var start = pdf.AsSpan().IndexOf(compressed);
        pdf.AsSpan(start + 2, compressed.Length - 2).Fill(0xFF);

        // PdfPig hands out the raw bytes when decoding fails; the e-invoice reader must reject them.
        Assert.Null(EInvoiceReader.TryRead(PdfTextExtractor.ExtractEmbeddedEInvoice(pdf)));
    }
}