using InvoiceSearch.Models;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class RuleSuggestionServiceTests
{
    private static int _uid;

    private static InvoiceSearchResult Doc(string from, bool isInvoice = true, bool manual = false, bool exported = false) => new()
    {
        Uid = (uint)++_uid,
        From = from,
        IsInvoice = isInvoice,
        ClassifiedManually = manual,
        ExportedDate = exported ? DateTime.Today : null
    };

    private static InvoiceSearchResult Excluded(string from) => Doc(from, isInvoice: false, manual: true);

    [Fact]
    public void WhenSenderHasTwoManualExclusionsThenAddressIsSuggested()
    {
        var docs = new[] { Excluded("Shop <news@shop.example>"), Excluded("news@shop.example") };

        var result = RuleSuggestionService.Suggest(docs);

        var suggestion = Assert.Single(result);
        Assert.Equal("news@shop.example", suggestion.Pattern);
        Assert.Equal(2, suggestion.ManualCount);
    }

    [Fact]
    public void WhenOnlyOneManualExclusionThenNothingIsSuggested()
    {
        Assert.Empty(RuleSuggestionService.Suggest([Excluded("a@x.example")]));
    }

    [Fact]
    public void WhenSenderHasConfirmedInvoiceThenNoSuggestion()
    {
        var docs = new[]
        {
            Excluded("a@x.example"), Excluded("a@x.example"),
            Doc("a@x.example", manual: true)
        };

        Assert.Empty(RuleSuggestionService.Suggest(docs));
    }

    [Fact]
    public void WhenSenderHasExportedInvoiceThenNoSuggestion()
    {
        var docs = new[]
        {
            Excluded("a@x.example"), Excluded("a@x.example"),
            Doc("a@x.example", exported: true)
        };

        Assert.Empty(RuleSuggestionService.Suggest(docs));
    }

    [Fact]
    public void WhenDomainSpansSendersThenDomainIsSuggestedWithoutDuplicateOfSameReach()
    {
        var docs = new[] { Excluded("a@x.example"), Excluded("b@x.example"), Excluded("b@x.example") };

        var patterns = RuleSuggestionService.Suggest(docs).Select(s => s.Pattern).ToList();

        Assert.Contains("@x.example", patterns);
        Assert.Contains("b@x.example", patterns);
        Assert.DoesNotContain("a@x.example", patterns);
    }

    [Fact]
    public void WhenAddressCoversSameAsDomainThenOnlyAddressIsSuggested()
    {
        var docs = new[] { Excluded("a@x.example"), Excluded("a@x.example") };

        var suggestion = Assert.Single(RuleSuggestionService.Suggest(docs));

        Assert.Equal("a@x.example", suggestion.Pattern);
    }

    [Fact]
    public void WhenPatternAlsoHitsAutomaticInvoicesThenCollateralIsCounted()
    {
        var docs = new[]
        {
            Excluded("a@x.example"), Excluded("a@x.example"),
            Doc("a@x.example"), Doc("a@x.example"), Doc("other@y.example")
        };

        var suggestion = Assert.Single(RuleSuggestionService.Suggest(docs));

        Assert.Equal(2, suggestion.CollateralCount);
    }

    [Fact]
    public void WhenRuleAlreadyExistsThenNoSuggestion()
    {
        var docs = new[] { Excluded("a@x.example"), Excluded("a@x.example") };
        var rules = new[] { new ClassificationRule { Name = "r", Pattern = "A@X.example", Action = "Exclude" } };

        Assert.Empty(RuleSuggestionService.Suggest(docs, rules));
    }

    [Fact]
    public void WhenExistingRuleCoversAllDocumentsThenNoSuggestion()
    {
        var docs = new[] { Excluded("a@x.example"), Excluded("a@x.example") };
        var rules = new[] { new ClassificationRule { Name = "r", Pattern = "x.example", Action = "Exclude" } };

        Assert.Empty(RuleSuggestionService.Suggest(docs, rules));
    }

    [Fact]
    public void WhenPatternWasRejectedThenNoSuggestion()
    {
        var docs = new[] { Excluded("a@x.example"), Excluded("a@x.example") };

        Assert.Empty(RuleSuggestionService.Suggest(docs, rejectedPatterns: ["a@x.example"]));
    }

    [Fact]
    public void WhenLeaveOneOutThenCoveredCountsOnlyDocumentsWithEnoughSiblings()
    {
        var docs = new[]
        {
            Excluded("a@x.example"), Excluded("a@x.example"), Excluded("a@x.example"),
            Excluded("single@y.example"),
            Doc("a@x.example", manual: true)
        };

        var evaluation = RuleSuggestionService.EvaluateLeaveOneOut([.. docs.Take(4)]);

        Assert.Equal(4, evaluation.ManualDocuments);
        Assert.Equal(3, evaluation.Covered);
        Assert.Equal(0, evaluation.ConfirmedInvoiceHits);
    }

    [Fact]
    public void WhenDocumentTextContainsPatternThenCollateralCountsIt()
    {
        var withText = Doc("other@y.example");
        var docs = new[] { Excluded("a@x.example"), Excluded("a@x.example"), withText };

        var suggestion = Assert.Single(RuleSuggestionService.Suggest(docs, textOf: d => d == withText ? "Kontakt: a@x.example" : null));

        Assert.Equal(1, suggestion.CollateralCount);
    }

    [Fact]
    public void WhenConfirmedInvoiceTextContainsPatternThenNoSuggestion()
    {
        var confirmed = Doc("other@y.example", manual: true);
        var docs = new[] { Excluded("a@x.example"), Excluded("a@x.example"), confirmed };

        Assert.Empty(RuleSuggestionService.Suggest(docs, textOf: d => d == confirmed ? "Impressum a@x.example" : null));
    }

    [Fact]
    public void WhenDomainIsFreeMailThenOnlyAddressesAreSuggested()
    {
        var docs = new[] { Excluded("a@gmail.com"), Excluded("a@gmail.com"), Excluded("b@gmail.com"), Excluded("b@gmail.com") };

        var patterns = RuleSuggestionService.Suggest(docs).Select(s => s.Pattern).ToList();

        Assert.DoesNotContain("@gmail.com", patterns);
        Assert.Contains("a@gmail.com", patterns);
    }

    [Fact]
    public void WhenDomainHitsComeFromOneAddressThenNoDomainSuggestion()
    {
        var docs = new[] { Excluded("a@x.example"), Excluded("a@x.example"), Excluded("a@x.example") };

        Assert.DoesNotContain(RuleSuggestionService.Suggest(docs), s => s.Pattern.StartsWith('@'));
    }
    [Theory]
    [InlineData("Name <a@x.example>", "a@x.example")]
    [InlineData("a@x.example", "a@x.example")]
    [InlineData("  Only Name ", "Only Name")]
    public void WhenExtractingAddressThenAngleBracketsAreStripped(string from, string expected)
    {
        Assert.Equal(expected, RuleSuggestionService.ExtractAddress(from));
    }
}