using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class InvoiceAmountVerifierTests
{
    [Theory]
    [InlineData(1234.56, "Gesamtbetrag 1.234,56 EUR")]
    [InlineData(1234.56, "Gesamtbetrag 1234,56 €")]
    [InlineData(1234.56, "Total due: $1,234.56")]
    [InlineData(1234.56, "Total 1234.56 GBP")]
    [InlineData(1234.56, "Summe 1 234,56 EUR")]
    [InlineData(1234.56, "Betrag CHF 1'234.56")]
    [InlineData(1234567.89, "Endbetrag 1.234.567,89 EUR")]
    [InlineData(12.5, "Zu zahlen: 12,50 EUR")]
    [InlineData(12.5, "Amount 12.5")]
    [InlineData(50, "Pauschale 50,- EUR")]
    [InlineData(50, "Pauschale 50,00 EUR")]
    [InlineData(50, "Total EUR 50")]
    [InlineData(0, "Rechnungsbetrag 0,00 EUR")]
    [InlineData(-19.99, "Gutschrift -19,99 EUR")]
    public void WhenAmountIsWrittenInTextThenItOccurs(double amount, string text)
    {
        Assert.True(InvoiceAmountVerifier.OccursIn((decimal)amount, text));
    }

    [Theory]
    [InlineData(123.45, "Rechnung Muster Software GmbH, Gesamtbetrag 89,00 EUR")]
    [InlineData(234.56, "Gesamtbetrag 1.234,56 EUR")]
    [InlineData(1234.5, "Gesamtbetrag 1.234,56 EUR")]
    [InlineData(34.56, "Gesamtbetrag 1234,56 EUR")]
    [InlineData(12.34, "Gesamtbetrag 12,345 kg")]
    [InlineData(50, "Pauschale 50,50 EUR")]
    [InlineData(1234, "Gesamtbetrag 1.234,56 EUR")]
    [InlineData(99.9, "Stadtwerke Rechnung")]
    public void WhenAmountIsNotWrittenInTextThenItDoesNotOccur(double amount, string text)
    {
        Assert.False(InvoiceAmountVerifier.OccursIn((decimal)amount, text));
    }
}
