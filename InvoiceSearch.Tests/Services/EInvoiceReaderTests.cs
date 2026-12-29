using System.IO;
using InvoiceSearch.Models;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class EInvoiceReaderTests
{
    internal static string Sample(string fileName)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", fileName));

    internal static string UblInvoice => Sample("XRechnung-UBL.xml");

    internal static string CiiInvoice => Sample("XRechnung-CII.xml");

    [Fact]
    public void WhenTextIsUblInvoiceThenPayableAmountDateSellerAndNumberAreRead()
    {
        var result = EInvoiceReader.TryRead(UblInvoice);

        Assert.Equal(new InvoiceAnalysis(true, 399.80m, "2026-11-03", "Muster Haustechnik GmbH & Co. KG", "RE-2026-0815") { MatchedRule = EInvoiceReader.MatchedRuleName }, result);
    }

    [Fact]
    public void WhenTextIsCiiInvoiceThenDuePayableAmountDateSellerAndNumberAreRead()
    {
        var result = EInvoiceReader.TryRead(CiiInvoice);

        Assert.Equal(new InvoiceAnalysis(true, 1234.49m, "2026-12-05", "Beispiel Bürobedarf AG", "2026-4711") { MatchedRule = EInvoiceReader.MatchedRuleName }, result);
    }

    /// <summary>
    /// Anonymized XRechnung 3.0 of Microsoft Deutschland (issue #85): UBL with default namespace and an embedded PDF,
    /// so the text is far longer than what the model gets.
    /// </summary>
    internal static string MicrosoftInvoice => Sample("XRechnung-UBL-Microsoft.xml");

    [Fact]
    public void WhenTextIsMicrosoftXRechnungThenPayableAmountDateSellerAndNumberAreRead()
    {
        var result = EInvoiceReader.TryRead(MicrosoftInvoice);

        Assert.True(MicrosoftInvoice.Length > ClassificationService.MaxModelTextLength);
        Assert.Equal(new InvoiceAnalysis(true, 15.16m, "2026-12-20", "Microsoft Deutschland GmbH", "DE-TI2600000042") { MatchedRule = EInvoiceReader.MatchedRuleName }, result);
    }

    [Fact]
    public void WhenUblSupplierHasNoLegalNameThenPartyNameIsUsed()
    {
        var text = UblInvoice.Replace(
            "<cbc:RegistrationName>Muster Haustechnik GmbH &amp; Co. KG</cbc:RegistrationName>", "",
            StringComparison.Ordinal);

        Assert.Equal("Muster Haustechnik", EInvoiceReader.TryRead(text)?.Issuer);
    }

    [Fact]
    public void WhenPayableAmountIsMissingThenGrossTotalIsUsed()
    {
        var text = CiiInvoice.Replace("<ram:DuePayableAmount>1234.49</ram:DuePayableAmount>", "", StringComparison.Ordinal);

        Assert.Equal(1234.49m, EInvoiceReader.TryRead(text)?.Amount);
    }

    [Fact]
    public void WhenXmlHasLeadingWhitespaceAndNoDeclarationThenItIsStillRead()
    {
        var text = "\r\n  " + CiiInvoice[CiiInvoice.IndexOf("<rsm:", StringComparison.Ordinal)..];

        Assert.True(EInvoiceReader.TryRead(text)?.IsInvoice);
    }

    [Fact]
    public void WhenDeclaredEncodingDiffersFromDecodedTextThenTextIsReadAsDecoded()
    {
        var text = CiiInvoice.Replace("encoding=\"UTF-8\"", "encoding=\"ISO-8859-1\"", StringComparison.Ordinal);

        Assert.Equal("Beispiel Bürobedarf AG", EInvoiceReader.TryRead(text)?.Issuer);
    }

    [Fact]
    public void WhenCiiTypeCodeIsCreditNoteThenItIsListedAsCreditNoteWithUnchangedAmount()
    {
        var text = CiiInvoice.Replace("<ram:TypeCode>380</ram:TypeCode>", "<ram:TypeCode>381</ram:TypeCode>", StringComparison.Ordinal);

        var result = EInvoiceReader.TryRead(text);

        Assert.Equal(new InvoiceAnalysis(true, 1234.49m, "2026-12-05", "Beispiel Bürobedarf AG", "2026-4711")
            { MatchedRule = EInvoiceReader.CreditNoteRuleName }, result);
    }

    [Fact]
    public void WhenUblInvoiceTypeCodeIsCreditNoteThenItIsListedAsCreditNote()
    {
        var text = UblInvoice.Replace("<cbc:InvoiceTypeCode>380</cbc:InvoiceTypeCode>",
            "<cbc:InvoiceTypeCode>381</cbc:InvoiceTypeCode>", StringComparison.Ordinal);

        var result = EInvoiceReader.TryRead(text);

        Assert.True(result!.IsInvoice);
        Assert.Equal(399.80m, result.Amount);
        Assert.Equal(EInvoiceReader.CreditNoteRuleName, result.MatchedRule);
    }

    [Fact]
    public void WhenUblRootIsCreditNoteThenItIsListedAsCreditNoteWithItsFields()
    {
        const string text = """
            <CreditNote xmlns="urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2"
                        xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                        xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
              <cbc:ID>GS-1</cbc:ID>
              <cbc:IssueDate>2026-10-01</cbc:IssueDate>
              <cac:AccountingSupplierParty><cac:Party><cac:PartyName><cbc:Name>Muster Versand</cbc:Name></cac:PartyName></cac:Party></cac:AccountingSupplierParty>
              <cac:LegalMonetaryTotal><cbc:PayableAmount currencyID="EUR">25.00</cbc:PayableAmount></cac:LegalMonetaryTotal>
            </CreditNote>
            """;

        var result = EInvoiceReader.TryRead(text);

        Assert.Equal(new InvoiceAnalysis(true, 25.00m, "2026-10-01", "Muster Versand", "GS-1")
            { MatchedRule = EInvoiceReader.CreditNoteRuleName }, result);
    }

    [Theory]
    [InlineData("<?xml version=\"1.0\"?><order xmlns=\"urn:example:order\"><total>10.00</total></order>")]
    [InlineData("<html><body>Rechnung 4711 über 99,90 EUR</body></html>")]
    [InlineData("Rechnung urn:oasis:names:specification:ubl:schema:xsd:Invoice-2 im Fließtext")]
    [InlineData("")]
    [InlineData(null)]
    public void WhenTextIsNoEInvoiceThenResultIsNull(string? text)
    {
        Assert.Null(EInvoiceReader.TryRead(text));
    }

    [Fact]
    public void WhenOtherXmlOnlyMentionsTheNamespaceThenResultIsNull()
    {
        const string text = """<doc xmlns:x="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"><x:Other/></doc>""";

        Assert.Null(EInvoiceReader.TryRead(text));
    }

    [Fact]
    public void WhenXmlIsBrokenThenResultIsNull()
    {
        var text = UblInvoice[..(UblInvoice.Length / 2)];

        Assert.Null(EInvoiceReader.TryRead(text));
    }

    [Fact]
    public void WhenXmlHasEntityExpansionDtdThenItIsRejectedWithoutThrowing()
    {
        const string text = """
            <?xml version="1.0"?>
            <!DOCTYPE Invoice [
              <!ENTITY a "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa">
              <!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;">
              <!ENTITY c "&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;">
            ]>
            <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                     xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
              <cbc:IssueDate>2026-01-01</cbc:IssueDate>
              <cbc:Note>&c;</cbc:Note>
            </Invoice>
            """;

        Assert.Null(EInvoiceReader.TryRead(text));
    }

    [Fact]
    public void WhenXmlReferencesExternalEntityThenItIsRejectedWithoutReadingTheFile()
    {
        var secret = Path.Combine(Path.GetTempPath(), $"einvoice-xxe-{Guid.NewGuid():N}.txt");
        File.WriteAllText(secret, "GEHEIM");
        try
        {
            var text = $"""
                <?xml version="1.0"?>
                <!DOCTYPE Invoice [ <!ENTITY xxe SYSTEM "{new Uri(secret).AbsoluteUri}"> ]>
                <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                         xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                         xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
                  <cac:AccountingSupplierParty><cac:Party><cac:PartyName><cbc:Name>&xxe;</cbc:Name></cac:PartyName></cac:Party></cac:AccountingSupplierParty>
                </Invoice>
                """;

            Assert.Null(EInvoiceReader.TryRead(text));
        }
        finally
        {
            File.Delete(secret);
        }
    }

    [Fact]
    public void WhenTextExceedsTheSizeLimitThenItIsNotParsed()
    {
        var padding = new string(' ', EInvoiceReader.MaxCharacters);
        var text = UblInvoice.Replace("<cbc:ID>", padding + "<cbc:ID>", StringComparison.Ordinal);

        Assert.Null(EInvoiceReader.TryRead(text));
    }

    [Theory]
    [InlineData("<cbc:PayableAmount currencyID=\"EUR\">399.80</cbc:PayableAmount>", "<cbc:PayableAmount currencyID=\"EUR\">399,80</cbc:PayableAmount>")]
    [InlineData("<cbc:IssueDate>2026-11-03</cbc:IssueDate>", "<cbc:IssueDate>03.11.2026</cbc:IssueDate>")]
    public void WhenFieldHasInvalidFormatThenFieldIsEmptyButInvoiceIsRecognized(string original, string replacement)
    {
        var text = UblInvoice
            .Replace(original, replacement, StringComparison.Ordinal)
            .Replace("<cbc:TaxInclusiveAmount currencyID=\"EUR\">499.80</cbc:TaxInclusiveAmount>", "", StringComparison.Ordinal);

        var result = EInvoiceReader.TryRead(text);

        Assert.True(result!.IsInvoice);
        Assert.True(result.Amount is null || result.InvoiceDate is null);
        Assert.Equal("Muster Haustechnik GmbH & Co. KG", result.Issuer);
    }

    [Fact]
    public void WhenUblHasNoInvoiceNumberThenNumberIsNullButInvoiceIsRecognized()
    {
        var text = UblInvoice.Replace("<cbc:ID>RE-2026-0815</cbc:ID>", "", StringComparison.Ordinal);

        var result = EInvoiceReader.TryRead(text);

        Assert.True(result!.IsInvoice);
        Assert.Null(result.InvoiceNumber);
    }

    [Fact]
    public void WhenCiiHasNoDocumentNumberThenContextIdIsNotUsed()
    {
        var text = CiiInvoice.Replace("<ram:ID>2026-4711</ram:ID>", "", StringComparison.Ordinal);

        var result = EInvoiceReader.TryRead(text);

        Assert.True(result!.IsInvoice);
        Assert.Null(result.InvoiceNumber);
    }

    [Fact]
    public void WhenInvoiceNumberContainsLineBreaksAndControlCharactersThenTheyAreRemoved()
    {
        var text = CiiInvoice.Replace("<ram:ID>2026-4711</ram:ID>",
            "<ram:ID>\n  2026&#x9;-&#x202E;4711\r\n</ram:ID>", StringComparison.Ordinal);

        Assert.Equal("2026 - 4711", EInvoiceReader.TryRead(text)?.InvoiceNumber);
    }

    [Fact]
    public void WhenInvoiceNumberIsTooLongThenNumberIsNull()
    {
        var text = UblInvoice.Replace("RE-2026-0815", new string('9', 65), StringComparison.Ordinal);

        var result = EInvoiceReader.TryRead(text);

        Assert.True(result!.IsInvoice);
        Assert.Null(result.InvoiceNumber);
    }

    private const string UblIssuerName = "<cbc:RegistrationName>Muster Haustechnik GmbH &amp; Co. KG</cbc:RegistrationName>";

    private const string CiiIssuerName = "<ram:Name>Beispiel Bürobedarf AG</ram:Name>";

    [Fact]
    public void WhenUblIssuerContainsControlAndDirectionCharactersThenTheyAreRemoved()
    {
        var text = UblInvoice.Replace(UblIssuerName,
            "<cbc:RegistrationName>Muster&#x202E; Haus&#x80;technik&#xA;GmbH</cbc:RegistrationName>", StringComparison.Ordinal);

        Assert.Equal("Muster Haus technik GmbH", EInvoiceReader.TryRead(text)?.Issuer);
    }

    [Fact]
    public void WhenCiiIssuerContainsControlAndDirectionCharactersThenTheyAreRemoved()
    {
        var text = CiiInvoice.Replace(CiiIssuerName,
            "<ram:Name>Beispiel&#x202E; Büro&#x80;bedarf&#x200B;&#xA;AG</ram:Name>", StringComparison.Ordinal);

        Assert.Equal("Beispiel Büro bedarf AG", EInvoiceReader.TryRead(text)?.Issuer);
    }

    [Fact]
    public void WhenUblIssuerIsLongerThanMaximumThenItIsDropped()
    {
        var text = UblInvoice.Replace(UblIssuerName,
            $"<cbc:RegistrationName>{new string('A', LenientIssuerConverter.MaxLength + 1)}</cbc:RegistrationName>", StringComparison.Ordinal);

        Assert.Equal("Muster Haustechnik", EInvoiceReader.TryRead(text)?.Issuer);
    }

    [Fact]
    public void WhenCiiIssuerIsLongerThanMaximumThenItIsDropped()
    {
        var text = CiiInvoice.Replace(CiiIssuerName,
            $"<ram:Name>{new string('A', LenientIssuerConverter.MaxLength + 1)}</ram:Name>", StringComparison.Ordinal);

        Assert.Null(EInvoiceReader.TryRead(text)?.Issuer);
    }

    [Fact]
    public void WhenIssuerHasMaximumLengthThenItIsKept()
    {
        var name = new string('A', LenientIssuerConverter.MaxLength);
        var text = CiiInvoice.Replace(CiiIssuerName, $"<ram:Name>{name}</ram:Name>", StringComparison.Ordinal);

        Assert.Equal(name, EInvoiceReader.TryRead(text)?.Issuer);
    }

    [Fact]
    public void WhenIssuerIsPlaceholderThenItIsEmpty()
    {
        var text = CiiInvoice.Replace(CiiIssuerName, "<ram:Name>unknown</ram:Name>", StringComparison.Ordinal);

        Assert.Null(EInvoiceReader.TryRead(text)?.Issuer);
    }}
