using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class InvoiceDateCorrectorTests
{
    private const string GermanSlashInvoice = """
        Muster Software GmbH
        Rechnung
        Belegdatum 09/11/2026
        Rechnungsnummer E0800ABCDE
        Kundennummer 4711
        Gesamtbetrag 12,50 EUR inkl. MwSt
        """;

    [Fact]
    public void WhenGermanDocumentHasSlashDateAndModelSwappedItThenDayAndMonthAreCorrected()
    {
        Assert.Equal("2026-11-09", InvoiceDateCorrector.Correct("2026-09-11", GermanSlashInvoice));
    }

    [Fact]
    public void WhenGermanDocumentHasSlashDateAndModelReadItRightThenDateIsKept()
    {
        Assert.Equal("2026-11-09", InvoiceDateCorrector.Correct("2026-11-09", GermanSlashInvoice));
    }

    [Fact]
    public void WhenServicePeriodShowsDayFirstThenSwappedDateIsCorrected()
    {
        const string text = """
            Invoice 2026-118
            Date: 03/11/2026
            Service period 01/10/2026 - 31/10/2026
            Total 40.00 EUR
            """;

        Assert.Equal("2026-11-03", InvoiceDateCorrector.Correct("2026-03-11", text));
    }

    [Fact]
    public void WhenGermanDocumentUsesDotsThenSwappedDateIsCorrected()
    {
        Assert.Equal("2026-11-09", InvoiceDateCorrector.Correct("2026-09-11", "Invoice / Rechnung vom 09.11.26"));
    }

    [Fact]
    public void WhenUsDocumentHasSlashDateThenModelDateIsKept()
    {
        const string text = """
            Example Corp.
            Invoice No. 88231
            Invoice Date: 11/09/2026
            Amount due: $120.00
            """;

        Assert.Equal("2026-11-09", InvoiceDateCorrector.Correct("2026-11-09", text));
    }

    [Fact]
    public void WhenUsDocumentShowsMonthFirstThenSwappedDateIsCorrectedToUsReading()
    {
        const string text = """
            Invoice Date: 11/09/2026
            Billing period 10/01/2026 - 10/31/2026
            Total $120.00
            """;

        Assert.Equal("2026-11-09", InvoiceDateCorrector.Correct("2026-09-11", text));
    }

    [Fact]
    public void WhenEnglishDocumentWritesMonthNameThenModelDateIsKept()
    {
        Assert.Equal("2026-11-09", InvoiceDateCorrector.Correct("2026-11-09", "Invoice date: November 9, 2026. Total due $50."));
    }

    [Fact]
    public void WhenEnglishDocumentHasOnlyAmbiguousDatesThenModelDateIsKept()
    {
        Assert.Equal("2026-09-11", InvoiceDateCorrector.Correct("2026-09-11", "Invoice date: 09/11/2026. Total due 50.00"));
    }

    [Fact]
    public void WhenDateDoesNotOccurInTextThenItIsKept()
    {
        Assert.Equal("2026-09-11", InvoiceDateCorrector.Correct("2026-09-11", "Rechnung vom 12. September 2026, Betrag 10 EUR"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("11.09.2026")]
    [InlineData("2026-11-13")]
    [InlineData("2026-05-05")]
    public void WhenDateIsMissingUnparsableOrNotSwappableThenItIsReturnedUnchanged(string? invoiceDate)
    {
        Assert.Equal(invoiceDate, InvoiceDateCorrector.Correct(invoiceDate, GermanSlashInvoice));
    }

    private const string BritishInvoice = """
        Example Trading Ltd
        Invoice No. 2026-031
        Invoice date: 05/03/2026
        Total due 80.00 GBP
        """;

    [Fact]
    public void WhenEnglishDateIsAmbiguousAndOnlySwappedReadingIsBeforeReceiptThenSwappedReadingIsTaken()
    {
        Assert.Equal("2026-03-05", InvoiceDateCorrector.Correct("2026-05-03", BritishInvoice, new DateTime(2026, 3, 15, 9, 30, 0)));
    }

    [Fact]
    public void WhenEnglishDateIsAmbiguousAndModelDateIsBeforeReceiptThenModelDateIsKept()
    {
        Assert.Equal("2026-03-05", InvoiceDateCorrector.Correct("2026-03-05", BritishInvoice, new DateTime(2026, 3, 15)));
        Assert.Equal("2026-05-03", InvoiceDateCorrector.Correct("2026-05-03", BritishInvoice, new DateTime(2026, 5, 4)));
    }

    [Fact]
    public void WhenModelDateIsOnlySlightlyAfterReceiptThenModelDateIsKept()
    {
        Assert.Equal("2026-05-03", InvoiceDateCorrector.Correct("2026-05-03", BritishInvoice, new DateTime(2026, 4, 30)));
    }

    [Fact]
    public void WhenBothReadingsAreAfterReceiptThenModelDateIsKept()
    {
        Assert.Equal("2026-05-03", InvoiceDateCorrector.Correct("2026-05-03", BritishInvoice, new DateTime(2026, 2, 20)));
    }

    [Fact]
    public void WhenSwappedReadingDoesNotOccurInTextThenModelDateIsKeptDespiteReceipt()
    {
        const string text = "Invoice date: May 3, 2026. Total due 80.00";

        Assert.Equal("2026-05-03", InvoiceDateCorrector.Correct("2026-05-03", text, new DateTime(2026, 3, 15)));
    }

    [Fact]
    public void WhenUsDocumentShowsMonthFirstThenReceiptDoesNotChangeTheDate()
    {
        const string text = """
            Example Corp.
            Invoice Date: 05/03/2026
            Billing period 04/01/2026 - 04/30/2026
            Amount due: $120.00
            """;

        Assert.Equal("2026-05-03", InvoiceDateCorrector.Correct("2026-05-03", text, new DateTime(2026, 3, 15)));
    }

    [Fact]
    public void WhenReceiptIsUnknownThenAmbiguousEnglishDateIsKept()
    {
        Assert.Equal("2026-05-03", InvoiceDateCorrector.Correct("2026-05-03", BritishInvoice, DateTime.MinValue));
        Assert.Equal("2026-05-03", InvoiceDateCorrector.Correct("2026-05-03", BritishInvoice));
    }

    [Fact]
    public void WhenDocumentHasConflictingUnambiguousDatesThenModelDateIsKept()
    {
        const string text = "Rechnung Datum 09/11/2026, Zeitraum 31/10/2026 und 10/31/2026";

        Assert.Equal("2026-09-11", InvoiceDateCorrector.Correct("2026-09-11", text));
    }
}
