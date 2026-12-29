using InvoiceSearch.Models;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class SimilarGroupServiceTests : WorkflowFixture
{
    private static uint _uid;

    private static readonly float[] s_payslip = [1f, 0f, 0f];
    private static readonly float[] s_nearPayslip = [0.9f, 0.3f, 0f];   // cosine 0.95 to s_payslip
    private static readonly float[] s_farFromPayslip = [0.6f, 0.8f, 0f]; // cosine 0.60 to s_payslip
    private static readonly float[] s_contract = [0f, 0f, 1f];

    private static InvoiceSearchResult Doc(
        bool isInvoice, bool manual = false, string from = "a@firma.example", string? hash = null,
        bool duplicate = false, bool exported = false) => new()
    {
        Uid = ++_uid,
        From = from,
        AttachmentName = $"dokument-{_uid}.pdf",
        IsInvoice = isInvoice,
        ClassifiedManually = manual,
        ContentHash = hash,
        IsDuplicate = duplicate,
        ExportedDate = exported ? DateTime.Today : null
    };

    private static StoredEmbedding Vector(InvoiceSearchResult d, float[] vector)
        => new(d.AccountId, d.Folder, d.Uid, d.AttachmentName, vector);

    [Fact]
    public void WhenSimilarDocumentIsClassifiedDifferentlyThenItJoinsTheGroupOfTheExample()
    {
        var example = Doc(isInvoice: false, manual: true);
        var member = Doc(isInvoice: true);

        var groups = SimilarGroupService.Build([example, member], [Vector(example, s_payslip), Vector(member, s_nearPayslip)]);

        var group = Assert.Single(groups);
        Assert.Equal(example, group.Example);
        var found = Assert.Single(group.Members);
        Assert.Equal(member, found.Document);
        Assert.Equal(95, found.Percent);
    }

    [Fact]
    public void WhenSimilarDocumentAgreesWithExampleThenNoGroup()
    {
        var example = Doc(isInvoice: false, manual: true);
        var agreeing = Doc(isInvoice: false);

        Assert.Empty(SimilarGroupService.Build([example, agreeing], [Vector(example, s_payslip), Vector(agreeing, s_nearPayslip)]));
    }

    [Fact]
    public void WhenSimilarityIsBelowHintThresholdThenNoGroup()
    {
        var example = Doc(isInvoice: false, manual: true);
        var other = Doc(isInvoice: true);

        Assert.Empty(SimilarGroupService.Build([example, other], [Vector(example, s_payslip), Vector(other, s_farFromPayslip)]));
    }

    [Fact]
    public void WhenMostSimilarDecisionAgreesThenDocumentJoinsNoGroup()
    {
        var rejected = Doc(isInvoice: false, manual: true);
        var confirmed = Doc(isInvoice: true, manual: true);
        var invoice = Doc(isInvoice: true);

        var groups = SimilarGroupService.Build(
            [rejected, confirmed, invoice],
            [Vector(rejected, s_payslip), Vector(confirmed, s_nearPayslip), Vector(invoice, s_nearPayslip)]);

        Assert.Empty(groups);
    }

    [Fact]
    public void WhenDocumentHasNoEmbeddingThenItIsLeftOut()
    {
        var example = Doc(isInvoice: false, manual: true);
        var withoutVector = Doc(isInvoice: true);

        Assert.Empty(SimilarGroupService.Build([example, withoutVector], [Vector(example, s_payslip)]));
    }

    [Fact]
    public void WhenCopiesOfTheSameContentAreSimilarThenOnlyTheOriginalIsListed()
    {
        var example = Doc(isInvoice: false, manual: true);
        var copy = Doc(isInvoice: true, hash: "h", duplicate: true);
        var original = Doc(isInvoice: true, hash: "h");

        var groups = SimilarGroupService.Build(
            [example, copy, original],
            [Vector(example, s_payslip), Vector(copy, s_nearPayslip), Vector(original, s_nearPayslip)]);

        Assert.Equal(original, Assert.Single(Assert.Single(groups).Members).Document);
    }

    [Fact]
    public void WhenDocumentIsCopyOfExampleThenItIsNotCompared()
    {
        var example = Doc(isInvoice: false, manual: true, hash: "h");
        var copy = Doc(isInvoice: true, hash: "h");

        Assert.Empty(SimilarGroupService.Build([example, copy], [Vector(example, s_payslip), Vector(copy, s_payslip)]));
    }

    [Fact]
    public void WhenSeveralGroupsExistThenLargestComesFirstAndMembersBySimilarity()
    {
        var payslip = Doc(isInvoice: false, manual: true);
        var contract = Doc(isInvoice: false, manual: true);
        var nearContract = Doc(isInvoice: true);
        var exact = Doc(isInvoice: true);
        var near = Doc(isInvoice: true);

        var groups = SimilarGroupService.Build(
            [payslip, contract, nearContract, exact, near],
            [Vector(payslip, s_payslip), Vector(contract, s_contract), Vector(nearContract, [0f, 0.1f, 1f]),
             Vector(near, s_nearPayslip), Vector(exact, s_payslip)]);

        Assert.Equal([payslip, contract], groups.Select(g => g.Example));
        Assert.Equal([exact, near], groups[0].Members.Select(m => m.Document));
    }

    [Fact]
    public void WhenGroupMembersShareAnAddressThenExcludeRuleIsSuggested()
    {
        var example = Doc(isInvoice: false, manual: true, from: "Lohn <lohn@neu.example>");
        var members = new[] { Doc(isInvoice: true, from: "Neu <lohn@neu.example>"), Doc(isInvoice: true, from: "lohn@neu.example") };
        var group = new SimilarGroup(example, [.. members.Select(m => new SimilarMember(m, 0.9))]);
        var unrelated = Doc(isInvoice: true, from: "rechnung@shop.example");

        var suggestion = SimilarGroupService.SuggestRule(group, group.Members, [example, .. members, unrelated]);

        Assert.NotNull(suggestion);
        Assert.Equal("lohn@neu.example", suggestion.Pattern);
        Assert.Equal(ClassificationRuleMatcher.ExcludeAction, suggestion.Action);
        Assert.Equal(2, suggestion.Covered);
        Assert.Equal(0, suggestion.Collateral);
    }

    [Fact]
    public void WhenExampleIsInvoiceThenIncludeRuleIsSuggested()
    {
        var example = Doc(isInvoice: true, manual: true);
        var members = new[] { Doc(isInvoice: false, from: "a@werk.example"), Doc(isInvoice: false, from: "b@werk.example") };
        var group = new SimilarGroup(example, [.. members.Select(m => new SimilarMember(m, 0.9))]);

        var suggestion = SimilarGroupService.SuggestRule(group, group.Members, [example, .. members]);

        Assert.NotNull(suggestion);
        Assert.Equal("@werk.example", suggestion.Pattern);
        Assert.Equal(ClassificationRuleMatcher.IncludeAction, suggestion.Action);
    }

    [Fact]
    public void WhenMembersShareOnlyAFreeMailDomainThenNoRule()
    {
        var example = Doc(isInvoice: false, manual: true);
        var members = new[] { Doc(isInvoice: true, from: "anna@gmx.de"), Doc(isInvoice: true, from: "bernd@gmx.de") };
        var group = new SimilarGroup(example, [.. members.Select(m => new SimilarMember(m, 0.9))]);

        Assert.Null(SimilarGroupService.SuggestRule(group, group.Members, [example, .. members]));
    }

    [Fact]
    public void WhenExcludeRuleWouldHitExportedInvoiceThenNoRule()
    {
        var example = Doc(isInvoice: false, manual: true);
        var members = new[] { Doc(isInvoice: true, from: "x@shop.example"), Doc(isInvoice: true, from: "x@shop.example") };
        var group = new SimilarGroup(example, [.. members.Select(m => new SimilarMember(m, 0.9))]);
        var exported = Doc(isInvoice: true, from: "x@shop.example", exported: true);

        Assert.Null(SimilarGroupService.SuggestRule(group, group.Members, [example, .. members, exported]));
    }

    [Fact]
    public void WhenOnlyOneMemberThenNoRule()
    {
        var example = Doc(isInvoice: false, manual: true);
        var member = Doc(isInvoice: true, from: "x@shop.example");
        var group = new SimilarGroup(example, [new SimilarMember(member, 0.9)]);

        Assert.Null(SimilarGroupService.SuggestRule(group, group.Members, [example, member]));
    }

    [Fact]
    public void WhenRuleWouldAlsoChangeOtherDocumentsThenTheyAreCounted()
    {
        var example = Doc(isInvoice: false, manual: true);
        var members = new[] { Doc(isInvoice: true, from: "x@shop.example"), Doc(isInvoice: true, from: "x@shop.example") };
        var group = new SimilarGroup(example, [.. members.Select(m => new SimilarMember(m, 0.9))]);
        var other = Doc(isInvoice: true, from: "x@shop.example");

        var suggestion = SimilarGroupService.SuggestRule(group, group.Members, [example, .. members, other]);

        Assert.Equal(1, suggestion?.Collateral);
    }

    [Fact]
    public void WhenRuleWithPatternExistsThenNoRule()
    {
        var example = Doc(isInvoice: false, manual: true);
        var members = new[] { Doc(isInvoice: true, from: "x@shop.example"), Doc(isInvoice: true, from: "x@shop.example") };
        var group = new SimilarGroup(example, [.. members.Select(m => new SimilarMember(m, 0.9))]);
        var rule = new ClassificationRule { Name = "r", Pattern = "X@shop.example", Action = ClassificationRuleMatcher.ExcludeAction };

        Assert.Null(SimilarGroupService.SuggestRule(group, group.Members, [example, .. members], [rule]));
    }

    [Fact]
    public void WhenGroupIsClassifiedLikeExampleThenDocumentsAndCopiesAreManualInCache()
    {
        var account = AddAccount();
        var sameContent = new byte[] { 9, 9, 9 };
        Cache.SaveCachedDocument(Document(account.Id, 1, isInvoice: false, name: "lohn.pdf") with { ClassifiedManually = true });
        Cache.SaveCachedDocument(Document(account.Id, 2, data: sameContent));
        Cache.SaveCachedDocument(Document(account.Id, 3, data: sameContent));
        Cache.SaveCachedDocument(Document(account.Id, 4));
        var documents = Cache.GetAllCachedResults();
        var example = documents.Single(d => d.Uid == 1);
        var member = documents.Single(d => d.Uid == 2);
        var group = new SimilarGroup(example, [new SimilarMember(member, 0.9)]);

        var changed = SimilarGroupService.ClassifyLikeExample(Cache, group, group.Members);

        var reloaded = Cache.GetAllCachedResults();
        Assert.All(reloaded.Where(d => d.Uid is 2 or 3), d => Assert.True(d.ClassifiedManually && !d.IsInvoice));
        Assert.True(reloaded.Single(d => d.Uid == 4) is { ClassifiedManually: false, IsInvoice: true });
        var result = Assert.Single(changed);
        Assert.True(result is { Uid: 2, IsInvoice: false, ClassifiedManually: true });
    }

    [Fact]
    public void WhenEmbeddingsOfSeveralModelsAreStoredThenOnlyThoseOfTheRequestedModelAreRead()
    {
        var account = AddAccount();
        Cache.SaveCachedDocument(Document(account.Id, 1) with { Embedding = [1f, 2f], EmbeddingModel = "bge-m3" });
        Cache.SaveCachedDocument(Document(account.Id, 2) with { Embedding = [3f, 4f], EmbeddingModel = "anderes" });
        Cache.SaveCachedDocument(Document(account.Id, 3));

        var embedding = Assert.Single(Cache.GetEmbeddings("bge-m3"));

        Assert.Equal(1u, embedding.Uid);
        Assert.Equal([1f, 2f], embedding.Vector);
        Assert.True(Cache.HasEmbeddings("anderes"));
        Assert.False(Cache.HasEmbeddings("fehlt"));
    }
}
