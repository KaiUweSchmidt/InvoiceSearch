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

    // A few hundred KB that inflate to more than the decode limit.
    private static readonly Lazy<byte[]> s_zipBomb = new(() => EmbeddedFilePdf.DeflatedZeros(PdfTextExtractor.MaxDecodedBytes + 1024 * 1024));

    [Fact]
    public void WhenContentStreamInflatesBeyondLimitThenExtractionThrowsInsteadOfFillingMemory()
    {
        var pdf = EmbeddedFilePdf.CreateWithEncodedContent("FlateDecode", s_zipBomb.Value);
        var before = GC.GetAllocatedBytesForCurrentThread();

        Assert.ThrowsAny<Exception>(() => PdfTextExtractor.ExtractText(pdf));

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 64 * 1024 * 1024);
    }

    [Fact]
    public void WhenEmbeddedFileInflatesBeyondLimitThenNoEInvoiceIsReturned()
    {
        var pdf = EmbeddedFilePdf.CreateWithDeflatedEmbeddedFile("Rechnung", "factur-x.xml", s_zipBomb.Value, size: 1000);
        var before = GC.GetAllocatedBytesForCurrentThread();

        Assert.Null(PdfTextExtractor.ExtractEmbeddedEInvoice(pdf));

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 64 * 1024 * 1024);
    }

    [Fact]
    public void WhenCompressedContentStreamIsWithinLimitThenTextIsExtracted()
    {
        var pdf = EmbeddedFilePdf.CreateWithEncodedContent("FlateDecode", EmbeddedFilePdf.Deflate(EmbeddedFilePdf.ContentOf("Rechnung 2026-4711")));

        Assert.Contains("Rechnung 2026-4711", PdfTextExtractor.ExtractText(pdf));
    }

    [Fact]
    public void WhenRunLengthContentIsSmallThenTextIsExtracted()
    {
        var content = EmbeddedFilePdf.ContentOf("Rechnung 2026-4711");
        byte[] encoded = [(byte)(content.Length - 1), .. content, 128];

        Assert.Contains("Rechnung 2026-4711", PdfTextExtractor.ExtractText(EmbeddedFilePdf.CreateWithEncodedContent("RunLengthDecode", encoded)));
    }

    [Theory]
    [InlineData("RunLengthDecode", 5 * 1024 * 1024)]
    [InlineData("LZWDecode", 100 * 1024)]
    public void WhenStreamCouldExpandBeyondLimitThenExtractionThrows(string filter, int encodedLength)
    {
        // Run-length pairs that each repeat a space 128 times; for LZW, zero bits are a valid run of code 0.
        var encoded = new byte[encodedLength];
        for (var i = 0; filter == "RunLengthDecode" && i < encoded.Length; i += 2)
            (encoded[i], encoded[i + 1]) = (129, (byte)' ');

        var ex = Assert.ThrowsAny<Exception>(() => PdfTextExtractor.ExtractText(EmbeddedFilePdf.CreateWithEncodedContent(filter, encoded)));

        // PdfPig fails on its own for some inputs; the stream must be stopped by the limit before decoding.
        Assert.Contains("decode to more than", ex.Message);
    }

    [Fact]
    public void WhenPdfUsesXrefStreamThenTextAndEInvoiceAreRead()
    {
        var pdf = EmbeddedFilePdf.CreateWithXrefStream("Rechnung 2026-4711", "factur-x.xml", CiiBytes);

        Assert.Contains("Rechnung 2026-4711", PdfTextExtractor.ExtractText(pdf));
        Assert.Equal(EInvoiceReaderTests.CiiInvoice, PdfTextExtractor.ExtractEmbeddedEInvoice(pdf));
    }

    [Theory]
    [InlineData("/XRef")]
    [InlineData("/XR#65f")]
    public void WhenXrefStreamInflatesBeyondLimitThenExtractionThrowsInsteadOfFillingMemory(string type)
    {
        // "#65" is an escaped "e" that PdfPig reads as /XRef. PdfPig catches the limit exception while it reads the\n        // xref stream and then fails with its own message, so only the thrown exception and the memory are checked.
        var pdf = EmbeddedFilePdf.CreateWithXrefStream("Rechnung", "factur-x.xml", CiiBytes, type, s_zipBomb.Value);
        var before = GC.GetAllocatedBytesForCurrentThread();

        Assert.ThrowsAny<Exception>(() => PdfTextExtractor.ExtractText(pdf));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 64 * 1024 * 1024);
    }

    [Fact]
    public void WhenXrefStreamIsBombThenNoEInvoiceIsReturned()
    {
        var pdf = EmbeddedFilePdf.CreateWithXrefStream("Rechnung", "factur-x.xml", CiiBytes, deflatedXref: s_zipBomb.Value);
        var before = GC.GetAllocatedBytesForCurrentThread();

        Assert.Null(PdfTextExtractor.ExtractEmbeddedEInvoice(pdf));

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 64 * 1024 * 1024);
    }

    [Fact]
    public void WhenXrefStreamDeclaresTooManyEntriesThenExtractionThrowsWithoutAllocating()
    {
        // PdfPig would list two billion object numbers before reading the (small) stream.
        var pdf = EmbeddedFilePdf.CreateWithXrefStream("Rechnung", "factur-x.xml", CiiBytes, size: "2000000000");
        var before = GC.GetAllocatedBytesForCurrentThread();

        var ex = Assert.ThrowsAny<Exception>(() => PdfTextExtractor.ExtractText(pdf));

        Assert.Contains("declares more than", ex.Message);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 64 * 1024 * 1024);
    }

    [Fact]
    public void WhenStoredAttachmentExceedsSizeLimitThenNoEInvoiceIsReadWithoutOpeningIt()
    {
        var pdf = EmbeddedFilePdf.Create("Rechnung", "factur-x.xml", CiiBytes);
        var oversized = new byte[AttachmentTextExtractor.MaxAttachmentBytes + 1];
        pdf.CopyTo(oversized, 0);

        Assert.Equal(EInvoiceReaderTests.CiiInvoice, PdfTextExtractor.ExtractEmbeddedEInvoice(pdf));
        Assert.Null(PdfTextExtractor.ExtractEmbeddedEInvoice(oversized));
    }
}