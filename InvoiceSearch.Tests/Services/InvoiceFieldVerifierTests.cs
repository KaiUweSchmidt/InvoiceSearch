using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class InvoiceFieldVerifierTests
{
    [Theory]
    [InlineData("Muster Software GmbH", "Rechnung der Muster Software GmbH, Hauptstraße 1")]
    [InlineData("Muster Software", "Rechnung der Muster Software GmbH")]
    [InlineData("Muster Software GmbH & Co. KG", "MUSTER SOFTWARE, Rechnung Nr. 5")]
    [InlineData("muster-software gmbh", "Muster Software GmbH")]
    [InlineData("Muster Software GmbH", "MusterSoftwareGmbH Rechnung")]
    [InlineData("Bäckerei Müller", "Baeckerei Mueller e.K.")]
    [InlineData("Baeckerei Mueller", "Bäckerei Müller")]
    [InlineData("Café Größe Ltd.", "Cafe Groesse Limited")]
    [InlineData("Mustermann, Erika", "Erika Mustermann, Beispielweg 3")]
    [InlineData("Beispiel Hosting S.à r.l.", "Beispiel Hosting, Luxemburg")]
    [InlineData("www.beispielshop.de", "Ihr Einkauf bei Beispielshop")]
    public void WhenIssuerOccursInTextThenItIsFound(string issuer, string text)
    {
        Assert.True(InvoiceFieldVerifier.IssuerOccursIn(issuer, text));
    }

    [Theory]
    [InlineData("Muster Software GmbH", "Rechnung der Stadtwerke Beispielstadt")]
    [InlineData("Beispiel Versand AG", "Rechnung der Beispiel Hosting GmbH")]
    [InlineData("GmbH", "Rechnung der Muster Software GmbH")]
    [InlineData("", "Rechnung der Muster Software GmbH")]
    public void WhenIssuerDoesNotOccurInTextThenItIsNotFound(string issuer, string text)
    {
        Assert.False(InvoiceFieldVerifier.IssuerOccursIn(issuer, text));
    }

    [Theory]
    [InlineData("RE-2026-0042", "Rechnungsnummer: RE-2026-0042")]
    [InlineData("re-2026-0042", "Rechnungsnummer: RE-2026-0042")]
    [InlineData("RE 2026 0042", "Rechnungsnummer: RE-2026-0042")]
    [InlineData("RE-2026-0042", "Rechnungs-Nr. RE 2026 / 0042")]
    [InlineData("RE-2026-0042", "Rechnungs-Nr.RE‑2026‑0042")]
    [InlineData("4711", "Invoice No. 4711, total 12.00 EUR")]
    public void WhenInvoiceNumberOccursInTextThenItIsFound(string number, string text)
    {
        Assert.True(InvoiceFieldVerifier.InvoiceNumberOccursIn(number, text));
    }

    [Theory]
    [InlineData("RE-2026-0043", "Rechnungsnummer: RE-2026-0042")]
    [InlineData("INV-123", "Rechnungsnummer: RE-2026-0042")]
    [InlineData("-", "Rechnungsnummer: RE-2026-0042")]
    public void WhenInvoiceNumberDoesNotOccurInTextThenItIsNotFound(string number, string text)
    {
        Assert.False(InvoiceFieldVerifier.InvoiceNumberOccursIn(number, text));
    }
}
