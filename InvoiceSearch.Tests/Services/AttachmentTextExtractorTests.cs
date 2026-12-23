using System.Text;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class AttachmentTextExtractorTests
{
    [Fact]
    public void WhenPdfTextContainsNullCharacterThenItBecomesASpace()
    {
        var pdf = EmbeddedFilePdf.Create(@"Rechnung RE\0002026 Betrag 123,45 EUR", "anhang.txt", "Anhang"u8.ToArray());

        var text = AttachmentTextExtractor.ExtractText("rechnung.pdf", pdf, null);

        Assert.DoesNotContain('\0', text);
        Assert.Contains("Rechnung RE 2026 Betrag 123,45 EUR", text);
    }

    [Fact]
    public void WhenTextAttachmentContainsControlCharactersThenTheyBecomeSpacesAndLineBreaksStay()
    {
        var data = Encoding.UTF8.GetBytes("Rechnung\0RE-1\u0001\u001B\r\n\tBetrag 5 EUR\u007F");

        var text = AttachmentTextExtractor.ExtractText("rechnung.txt", data, "utf-8");

        Assert.Equal("Rechnung RE-1  \r\n\tBetrag 5 EUR ", text);
    }

    [Fact]
    public void WhenCharsetIsIso88591ThenUmlautsAreDecoded()
    {
        var data = Encoding.Latin1.GetBytes("Größe Äpfel Übermaß");

        Assert.Equal("Größe Äpfel Übermaß", AttachmentTextExtractor.DecodeText(data, "iso-8859-1"));
    }

    [Fact]
    public void WhenCharsetIsWindows1252ThenEuroSignIsDecoded()
    {
        byte[] data = [0x80, 0x20, 0x31, 0x32];

        Assert.Equal("€ 12", AttachmentTextExtractor.DecodeText(data, "windows-1252"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("x-unbekannt")]
    public void WhenCharsetIsMissingOrUnknownThenUtf8IsUsed(string? charset)
    {
        var data = Encoding.UTF8.GetBytes("Größe");

        Assert.Equal("Größe", AttachmentTextExtractor.DecodeText(data, charset));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("x-unbekannt")]
    public void WhenCharsetIsMissingAndTextIsNoValidUtf8ThenWindows1252IsUsed(string? charset)
    {
        byte[] data = [0x47, 0x72, 0xF6, 0xDF, 0x65, 0x20, 0x80]; // "Größe €" in Windows-1252

        Assert.Equal("Größe €", AttachmentTextExtractor.DecodeText(data, charset));
    }

    [Fact]
    public void WhenCharsetIsMissingAndTextHasUtf16BomThenUtf16IsUsedWithoutBom()
    {
        var data = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Größe")).ToArray();

        Assert.Equal("Größe", AttachmentTextExtractor.DecodeText(data, null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("utf-8")]
    public void WhenTextHasUtf8BomThenBomIsNotPartOfText(string? charset)
    {
        var data = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("Größe")).ToArray();

        Assert.Equal("Größe", AttachmentTextExtractor.DecodeText(data, charset));
    }

    [Fact]
    public void WhenExtractTextCalledForTextFileThenCharsetIsUsed()
    {
        var data = Encoding.Latin1.GetBytes("Gebühr");

        Assert.Equal("Gebühr", AttachmentTextExtractor.ExtractText("rechnung.csv", data, "ISO-8859-1"));
    }

    [Theory]
    [InlineData("rechnung.pdf")]
    [InlineData("RECHNUNG.PDF")]
    [InlineData("daten.csv")]
    [InlineData("mail.htm")]
    [InlineData("info.txt")]
    [InlineData("Daten.XML")]
    [InlineData("Rechnung.Pdf")]
    [InlineData("Rechnung 03.2026.pdf")]
    public void WhenFileHasSupportedExtensionThenIsSupportedReturnsTrue(string fileName)
    {
        Assert.True(AttachmentTextExtractor.IsSupported(fileName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("pdf")]
    [InlineData("archiv.zip")]
    [InlineData("Rechnung.docx")]
    [InlineData("rechnung.pdf.exe")]
    [InlineData("bild.png")]
    public void WhenFileHasOtherExtensionThenIsSupportedReturnsFalse(string? fileName)
    {
        Assert.False(AttachmentTextExtractor.IsSupported(fileName));
    }
}
