using InvoiceSearch.Models;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class ClassificationRuleMatcherTests
{
    private static ClassificationRule Rule(string name, string pattern, string action = ClassificationRuleMatcher.ExcludeAction)
        => new() { Name = name, Pattern = pattern, Action = action };

    [Fact]
    public void WhenPatternIsSubstringOfDocumentTextThenRuleMatches()
    {
        var input = new ClassificationInput("Ihre Gehaltsabrechnung für Mai");

        Assert.True(ClassificationRuleMatcher.IsMatch("abrechnung", input));
    }

    [Fact]
    public void WhenCaseDiffersThenSubstringStillMatches()
    {
        var input = new ClassificationInput("RECHNUNG Nr. 4711");

        Assert.True(ClassificationRuleMatcher.IsMatch("rechnung nr", input));
    }

    [Fact]
    public void WhenPatternIsNotContainedThenRuleDoesNotMatch()
    {
        var input = new ClassificationInput("Rechnung", "shop@example.com", "Ihre Bestellung", "invoice.pdf");

        Assert.False(ClassificationRuleMatcher.IsMatch("Kontoauszug", input));
    }

    [Fact]
    public void WhenPatternIsSlashDelimitedThenItIsTreatedAsRegex()
    {
        var input = new ClassificationInput("Rechnungsnummer: RE-2024-0815");

        Assert.True(ClassificationRuleMatcher.IsMatch(@"/re-\d{4}-\d+/", input));
        Assert.False(ClassificationRuleMatcher.IsMatch(@"/re-\d{5}/", input));
    }

    [Fact]
    public void WhenSlashDelimitedPatternThenRegexSemanticsApplyInsteadOfLiteralText()
    {
        var input = new ClassificationInput("Preis: a.c");

        Assert.True(ClassificationRuleMatcher.IsMatch("/a.c/", new ClassificationInput("abc")));
        Assert.False(ClassificationRuleMatcher.IsMatch("/^a.c$/", input));
    }

    [Fact]
    public void WhenRegexIsInvalidThenRuleDoesNotMatchAndDoesNotThrow()
    {
        var input = new ClassificationInput("[unclosed text");

        Assert.False(ClassificationRuleMatcher.IsMatch("/[unclosed/", input));
    }

    [Fact]
    public void WhenRegexIsInvalidThenValidationFailsWithMessage()
    {
        var valid = ClassificationRuleMatcher.TryValidatePattern("/(abc/", out var error);

        Assert.False(valid);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData("Gehaltsabrechnung")]
    [InlineData(@"/^\d+$/")]
    [InlineData("/")]
    public void WhenPatternIsSubstringOrValidRegexThenValidationSucceeds(string pattern)
    {
        Assert.True(ClassificationRuleMatcher.TryValidatePattern(pattern, out var error));
        Assert.Null(error);
    }

    [Fact]
    public void WhenPatternIsEmptyThenRuleDoesNotMatch()
    {
        Assert.False(ClassificationRuleMatcher.IsMatch("", new ClassificationInput("anything")));
    }

    [Fact]
    public void WhenPatternMatchesSenderThenRuleMatches()
    {
        var input = new ClassificationInput("Dokument", From: "Lohnbuero <lohn@firma.de>");

        Assert.True(ClassificationRuleMatcher.IsMatch("lohn@firma.de", input));
    }

    [Fact]
    public void WhenPatternMatchesSubjectThenRuleMatches()
    {
        var input = new ClassificationInput("Dokument", Subject: "Ihre Telekom Rechnung Mai");

        Assert.True(ClassificationRuleMatcher.IsMatch("telekom", input));
    }

    [Fact]
    public void WhenPatternMatchesAttachmentNameThenRuleMatches()
    {
        var input = new ClassificationInput("Dokument", AttachmentName: "Kontoauszug_2024_05.pdf");

        Assert.True(ClassificationRuleMatcher.IsMatch("/^kontoauszug_\\d{4}/", input));
    }

    [Fact]
    public void WhenExcludeAndIncludeBothMatchThenExcludeWins()
    {
        var include = Rule("Telekom", "telekom", ClassificationRuleMatcher.IncludeAction);
        var exclude = Rule("Mahnung", "mahnung");
        var input = new ClassificationInput("Telekom Mahnung");

        var match = ClassificationRuleMatcher.FindMatch([include, exclude], input);

        Assert.Same(exclude, match);
    }

    [Fact]
    public void WhenOnlyIncludeMatchesThenIncludeIsReturned()
    {
        var include = Rule("Telekom", "telekom", ClassificationRuleMatcher.IncludeAction);
        var exclude = Rule("Mahnung", "mahnung");

        var match = ClassificationRuleMatcher.FindMatch([exclude, include], new ClassificationInput("Telekom Rechnung"));

        Assert.Same(include, match);
    }

    [Fact]
    public void WhenNoRuleMatchesThenFindMatchReturnsNull()
    {
        var rules = new[] { Rule("Mahnung", "mahnung"), Rule("Telekom", "telekom", ClassificationRuleMatcher.IncludeAction) };

        Assert.Null(ClassificationRuleMatcher.FindMatch(rules, new ClassificationInput("Stadtwerke Rechnung")));
    }

    [Fact]
    public void WhenRulesAreNullThenFindMatchReturnsNull()
    {
        Assert.Null(ClassificationRuleMatcher.FindMatch(null, new ClassificationInput("text")));
    }

    [Fact]
    public void WhenActionIsUnknownThenRuleIsIgnored()
    {
        var rules = new[] { Rule("Seltsam", "text", "Something") };

        Assert.Null(ClassificationRuleMatcher.FindMatch(rules, new ClassificationInput("text")));
    }
}
