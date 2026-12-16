using System.IO;
using InvoiceSearch.CommandLine;

namespace InvoiceSearch.Tests.CommandLine;

public class CommandLineOptionsTests
{
    private static CommandLineOptions Parse(params string[] args)
    {
        Assert.True(CommandLineOptions.TryParse(args, out var options, out var error), error);
        return options;
    }

    private static string Error(params string[] args)
    {
        Assert.False(CommandLineOptions.TryParse(args, out _, out var error));
        return error;
    }

    [Fact]
    public void WhenSwitchesAreCombinedThenAllAreSet()
    {
        var options = Parse("--export", "--SEARCH", "--reclassify");

        Assert.Equal(new CommandLineOptions { Search = true, Reclassify = true, Export = true }, options);
    }

    [Fact]
    public void WhenExportPathIsRelativeThenItIsResolved()
    {
        Assert.Equal(Path.GetFullPath("ablage"), Parse("--export", "--export-path", "ablage").ExportPath);
    }

    [Fact]
    public void WhenHelpIsGivenThenNoActionIsNeeded()
    {
        Assert.True(Parse("--help").Help);
    }

    [Theory]
    [InlineData("--unbekannt")]
    [InlineData("suche")]
    public void WhenArgumentIsUnknownThenItIsNamed(string argument)
    {
        Assert.Contains(argument, Error("--search", argument));
    }

    [Fact]
    public void WhenNoActionIsGivenThenParsingFails()
    {
        Assert.Contains("--search", Error());
    }

    [Fact]
    public void WhenExportPathIsGivenWithoutExportThenParsingFails()
    {
        Assert.Contains("--export", Error("--search", "--export-path", @"C:\Ablage"));
    }

    [Theory]
    [InlineData("--export", "--export-path")]
    [InlineData("--export", "--export-path", "")]
    [InlineData("--export-path", "--export")]
    public void WhenExportPathHasNoValueThenParsingFails(params string[] args)
    {
        Assert.Contains("fehlt", Error(args));
    }

    [Fact]
    public void WhenTrailingBackslashEscapedTheQuoteThenParsingFails()
    {
        Assert.Contains("Anführungszeichen", Error("--export", "--export-path", "C:\\Ablage\" --search"));
    }
}
