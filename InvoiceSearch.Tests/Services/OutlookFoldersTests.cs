using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class OutlookFoldersTests
{
    [Theory]
    [InlineData(@"\\a@example.com\Gelöschte Elemente", @"\\a@example.com\Gelöschte Elemente", true)]
    [InlineData(@"\\a@example.com\Gelöschte Elemente\Unterordner", @"\\a@example.com\Gelöschte Elemente", true)]
    [InlineData(@"\\A@EXAMPLE.COM\gelöschte elemente\x", @"\\a@example.com\Gelöschte Elemente", true)]
    [InlineData(@"\\a@example.com\Gelöschte Elemente alt", @"\\a@example.com\Gelöschte Elemente", false)]
    [InlineData(@"\\a@example.com\Posteingang", @"\\a@example.com\Gelöschte Elemente", false)]
    [InlineData(@"\\b@example.com\Gelöschte Elemente", @"\\a@example.com\Gelöschte Elemente", false)]
    public void WhenPathIsComparedWithRootThenSubtreeIsRecognized(string path, string root, bool expected)
    {
        Assert.Equal(expected, OutlookFolders.IsInSubtree(path, root));
    }

    [Fact]
    public void WhenFoldersAreExcludedThenAllOthersAreSearched()
    {
        var available = new[] { @"\\a\Posteingang", @"\\a\Posteingang\Privat", @"\\b\Posteingang" };

        var folders = OutlookFolders.SelectForSearch(available, [@"\\A\POSTEINGANG\PRIVAT", @"\\gibt\es nicht"]);

        Assert.Equal([@"\\a\Posteingang", @"\\b\Posteingang"], folders);
    }

    [Fact]
    public void WhenNothingIsExcludedThenNewFoldersAreSearchedAutomatically()
    {
        var folders = OutlookFolders.SelectForSearch([@"\\a\Posteingang", @"\\neu\Posteingang"], []);

        Assert.Equal(2, folders.Count);
    }
}
