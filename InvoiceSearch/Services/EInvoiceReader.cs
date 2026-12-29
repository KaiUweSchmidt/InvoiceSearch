using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// Reads structured e-invoices (XRechnung/EN 16931 in UBL or CII syntax) directly from their XML,
/// without asking the model. Recognition works on the document text, so cached documents can be
/// reclassified as well.
/// </summary>
public static class EInvoiceReader
{
    /// <summary>Shown in the "Regel" column when the e-invoice decided and no user rule matched.</summary>
    public const string MatchedRuleName = "E-Rechnung";

    /// <summary>Shown in the "Regel" column for an e-invoice credit note, so it can be told apart from an invoice.</summary>
    public const string CreditNoteRuleName = "E-Rechnung (Gutschrift)";

    // Real XRechnungen with embedded attachments reach a few MB; anything far beyond is not read as XML.
    public const int MaxCharacters = 20_000_000;

    private const string CreditNoteTypeCode = "381";

    private static readonly XNamespace s_ublInvoice = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
    private static readonly XNamespace s_ublCreditNote = "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2";
    private static readonly XNamespace s_cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
    private static readonly XNamespace s_cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
    private static readonly XNamespace s_rsm = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
    private static readonly XNamespace s_ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";
    private static readonly XNamespace s_udt = "urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100";

    private static readonly XmlReaderSettings s_readerSettings = new()
    {
        // Attachments come from arbitrary senders: no DTD, no entity expansion, no external resources.
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxCharacters,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true
    };

    /// <summary>
    /// Returns the analysis if the text is a UBL or CII e-invoice, otherwise <c>null</c>.
    /// A credit note counts as invoice too (it goes to the tax advisor as well) and is marked by
    /// <see cref="CreditNoteRuleName"/>; its amount is read as stated, not negated. Broken or foreign XML returns <c>null</c> and never throws.
    /// </summary>
    public static InvoiceAnalysis? TryRead(string? documentText)
    {
        if (!LooksLikeEInvoice(documentText))
            return null;

        XElement root;
        try
        {
            using var reader = XmlReader.Create(new StringReader(documentText!), s_readerSettings);
            root = XDocument.Load(reader).Root!;
        }
        catch (XmlException)
        {
            return null;
        }

        if (root.Name == s_ublInvoice + "Invoice")
            return ReadUbl(root, isCreditNote: Value(root.Element(s_cbc + "InvoiceTypeCode")) == CreditNoteTypeCode);
        if (root.Name == s_ublCreditNote + "CreditNote")
            return ReadUbl(root, isCreditNote: true);
        if (root.Name == s_rsm + "CrossIndustryInvoice")
            return ReadCii(root);

        return null;
    }

    /// <summary>
    /// Cheap pre-check so that PDF text and ordinary XML are not parsed at all.
    /// </summary>
    private static bool LooksLikeEInvoice(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxCharacters)
            return false;

        var start = text.AsSpan().TrimStart();
        if (start.IsEmpty || start[0] != '<')
            return false;

        return text.Contains(s_ublInvoice.NamespaceName, StringComparison.Ordinal)
            || text.Contains(s_ublCreditNote.NamespaceName, StringComparison.Ordinal)
            || text.Contains(s_rsm.NamespaceName, StringComparison.Ordinal);
    }

    private static InvoiceAnalysis ReadUbl(XElement root, bool isCreditNote)
    {
        var monetaryTotal = root.Element(s_cac + "LegalMonetaryTotal");
        var amount = ParseAmount(monetaryTotal?.Element(s_cbc + "PayableAmount"))
            ?? ParseAmount(monetaryTotal?.Element(s_cbc + "TaxInclusiveAmount"));

        var party = root.Element(s_cac + "AccountingSupplierParty")?.Element(s_cac + "Party");
        var issuer = Issuer(party?.Element(s_cac + "PartyLegalEntity")?.Element(s_cbc + "RegistrationName"))
            ?? Issuer(party?.Element(s_cac + "PartyName")?.Element(s_cbc + "Name"));

        var date = ParseDate(Value(root.Element(s_cbc + "IssueDate")), "yyyy-MM-dd");
        var number = LenientInvoiceNumberConverter.Normalize(Value(root.Element(s_cbc + "ID")));

        return Result(isCreditNote, amount, date, issuer, number);
    }

    private static InvoiceAnalysis ReadCii(XElement root)
    {
        var document = root.Element(s_rsm + "ExchangedDocument");
        var isCreditNote = Value(document?.Element(s_ram + "TypeCode")) == CreditNoteTypeCode;
        var date = ParseDate(Value(document?.Element(s_ram + "IssueDateTime")?.Element(s_udt + "DateTimeString")), "yyyyMMdd");
        var number = LenientInvoiceNumberConverter.Normalize(Value(document?.Element(s_ram + "ID")));

        var transaction = root.Element(s_rsm + "SupplyChainTradeTransaction");
        var issuer = Issuer(transaction?.Element(s_ram + "ApplicableHeaderTradeAgreement")
            ?.Element(s_ram + "SellerTradeParty")?.Element(s_ram + "Name"));

        var summation = transaction?.Element(s_ram + "ApplicableHeaderTradeSettlement")
            ?.Element(s_ram + "SpecifiedTradeSettlementHeaderMonetarySummation");
        var amount = ParseAmount(summation?.Element(s_ram + "DuePayableAmount"))
            ?? ParseAmount(summation?.Element(s_ram + "GrandTotalAmount"));

        return Result(isCreditNote, amount, date, issuer, number);
    }

    private static InvoiceAnalysis Result(bool isCreditNote, decimal? amount, string? date, string? issuer, string? number)
        => new(true, amount, date, issuer, number) { MatchedRule = isCreditNote ? CreditNoteRuleName : MatchedRuleName };

    // The XML comes from an arbitrary sender, just like the model answer: same cleaning and length limit.
    private static string? Issuer(XElement? element)
        => ModelAnswerText.Clean(Value(element), LenientIssuerConverter.MaxLength);

    private static string? Value(XElement? element)
    {
        var value = element?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static decimal? ParseAmount(XElement? element)
        => decimal.TryParse(Value(element), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var amount)
            ? amount
            : null;

    private static string? ParseDate(string? value, string format)
        => DateOnly.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;
}
