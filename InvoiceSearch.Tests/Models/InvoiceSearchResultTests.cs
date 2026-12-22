using InvoiceSearch.Models;

namespace InvoiceSearch.Tests.Models;

public class InvoiceSearchResultTests
{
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
