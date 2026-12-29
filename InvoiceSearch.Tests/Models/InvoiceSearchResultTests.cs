using InvoiceSearch.Models;

namespace InvoiceSearch.Tests.Models;

public class InvoiceSearchResultTests
{
    private static readonly DateTime s_received = new(2026, 11, 10, 8, 30, 0);

    [Theory]
    [InlineData("2026-11-09", "09.11.2026")]
    [InlineData("2026-11-17", "17.11.2026")]
    public void WhenInvoiceDateIsBeforeOrShortlyAfterReceiptThenItIsPlausible(string invoiceDate, string expectedText)
    {
        var result = new InvoiceSearchResult { ReceivedDate = s_received, InvoiceDate = invoiceDate };

        Assert.False(result.IsInvoiceDateImplausible);
        Assert.Equal(expectedText, result.InvoiceDateText);
    }

    [Theory]
    [InlineData("2026-11-17", false)]
    [InlineData("2026-11-18", true)]
    [InlineData("kein Datum", false)]
    [InlineData(null, false)]
    public void WhenStaticCheckIsUsedThenItAgreesWithTheProperty(string? invoiceDate, bool expected)
    {
        Assert.Equal(expected, InvoiceSearchResult.IsDateImplausible(invoiceDate, s_received));
        Assert.Equal(expected, new InvoiceSearchResult { ReceivedDate = s_received, InvoiceDate = invoiceDate }.IsInvoiceDateImplausible);
    }

    [Fact]
    public void WhenInvoiceDateIsWellAfterReceiptThenItIsMarked()
    {
        var result = new InvoiceSearchResult { ReceivedDate = new DateTime(2026, 9, 12), InvoiceDate = "2026-11-09" };

        Assert.True(result.IsInvoiceDateImplausible);
        Assert.Equal("09.11.2026 ⚠", result.InvoiceDateText);
    }

    [Fact]
    public void WhenInvoiceDateIsNotIsoThenItIsShownUnchanged()
    {
        var result = new InvoiceSearchResult { ReceivedDate = s_received, InvoiceDate = "unbekannt" };

        Assert.Equal("unbekannt", result.InvoiceDateText);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unbekannt")]
    public void WhenInvoiceDateIsMissingOrUnparsableThenItIsNotMarked(string? invoiceDate)
    {
        var result = new InvoiceSearchResult { ReceivedDate = s_received, InvoiceDate = invoiceDate };

        Assert.False(result.IsInvoiceDateImplausible);
    }

    [Fact]
    public void WhenReceivedDateIsUnknownThenInvoiceDateIsNotMarked()
    {
        var result = new InvoiceSearchResult { InvoiceDate = "2026-11-09" };

        Assert.False(result.IsInvoiceDateImplausible);
    }

    [Fact]
    public void WhenAmountIsUncertainThenWarningSignIsShown()
    {
        Assert.Equal(" ⚠", new InvoiceSearchResult { InvoiceAmount = 123.45m, IsAmountUncertain = true }.AmountWarning);
        Assert.Equal(string.Empty, new InvoiceSearchResult { InvoiceAmount = 123.45m }.AmountWarning);
    }

    [Fact]
    public void WhenCachedDocumentHasUncertainAmountThenSearchResultKeepsTheMark()
    {
        var result = new CachedDocument { InvoiceAmount = 123.45m, IsAmountUncertain = true }.ToSearchResult();

        Assert.True(result.IsAmountUncertain);
    }

    [Fact]
    public void WhenIssuerOrNumberIsUncertainThenWarningSignIsShown()
    {
        var uncertain = new InvoiceSearchResult
        {
            InvoiceIssuer = "Erfunden AG", IsIssuerUncertain = true, InvoiceNumber = "X-99", IsInvoiceNumberUncertain = true
        };
        var certain = new InvoiceSearchResult { InvoiceIssuer = "Muster GmbH", InvoiceNumber = "RE-1" };

        Assert.Equal("Erfunden AG ⚠", uncertain.InvoiceIssuerText);
        Assert.Equal("X-99 ⚠", uncertain.InvoiceNumberText);
        Assert.Equal("Muster GmbH", certain.InvoiceIssuerText);
        Assert.Equal("RE-1", certain.InvoiceNumberText);
    }

    [Fact]
    public void WhenCachedDocumentHasUncertainIssuerAndNumberThenSearchResultKeepsTheMarks()
    {
        var result = new CachedDocument { IsIssuerUncertain = true, IsInvoiceNumberUncertain = true }.ToSearchResult();

        Assert.True(result.IsIssuerUncertain);
        Assert.True(result.IsInvoiceNumberUncertain);
    }

    [Fact]
    public void WhenCreatedWithDefaultsThenStringPropertiesAreEmpty()
    {
        var result = new InvoiceSearchResult();

        Assert.Equal(string.Empty, result.From);
        Assert.Equal(string.Empty, result.Subject);
        Assert.Equal(string.Empty, result.AttachmentName);
        Assert.Equal(string.Empty, result.DocumentText);
    }

    [Fact]
    public void WhenCreatedWithDefaultsThenNullablePropertiesAreNull()
    {
        var result = new InvoiceSearchResult();

        Assert.Null(result.InvoiceAmount);
        Assert.Null(result.InvoiceDate);
        Assert.Null(result.InvoiceIssuer);
        Assert.Null(result.ExportedDate);
    }

    [Fact]
    public void WhenCreatedWithDefaultsThenIsExcludedIsFalse()
    {
        var result = new InvoiceSearchResult();

        Assert.False(result.IsExcluded);
    }

    [Fact]
    public void WhenContentHashIsEqualThenDocumentsInOtherAccountsAreCopies()
    {
        var a = new InvoiceSearchResult { AccountId = 1, Uid = 1, ContentHash = "abc" };
        var b = new InvoiceSearchResult { AccountId = 2, Uid = 9, ContentHash = "abc" };

        Assert.True(a.IsCopyOf(b));
    }

    [Fact]
    public void WhenBothHaveNoContentHashThenOnlyTheSameDocumentIsACopy()
    {
        var a = new InvoiceSearchResult { AccountId = 1, Uid = 1, AttachmentName = "a.pdf" };
        var b = new InvoiceSearchResult { AccountId = 2, Uid = 9, AttachmentName = "a.pdf" };

        Assert.False(a.IsCopyOf(b));
        Assert.True(a.IsCopyOf(a with { Subject = "geändert" }));
    }

    [Fact]
    public void WhenSeveralCopiesExistThenCopiesTextNamesOriginalAndDuplicate()
    {
        Assert.Equal(string.Empty, new InvoiceSearchResult().CopiesText);
        Assert.Equal("Original (2×)", new InvoiceSearchResult { CopyCount = 2 }.CopiesText);
        Assert.Equal("Dublette (3×)", new InvoiceSearchResult { CopyCount = 3, IsDuplicate = true }.CopiesText);
    }
}
