using System.Windows;
using System.Windows.Controls;
using InvoiceSearch.Data;
using InvoiceSearch.Models;
using InvoiceSearch.Services;

namespace InvoiceSearch;

/// <summary>
/// Shows groups of documents that resemble a manual decision but are classified differently, and classifies them
/// like the example or turns their shared sender into a rule, each only after the user confirms.
/// </summary>
public partial class SimilarDocumentsWindow : Window
{
    private readonly DocumentCacheRepository _cache = new();
    private readonly ClassificationRuleRepository _rules = new();
    private readonly Dictionary<InvoiceSearchResult, string> _texts = [];
    private List<InvoiceSearchResult> _documents = [];
    private GroupRuleSuggestion? _ruleSuggestion;

    /// <summary>Raised after documents were classified by hand; the overview applies it to them and their copies.</summary>
    public event Action<IReadOnlyList<InvoiceSearchResult>>? DocumentsClassified;

    public SimilarDocumentsWindow()
    {
        InitializeComponent();
        LoadGroups();
    }

    private SimilarGroup? SelectedGroup => GroupList.SelectedItem as SimilarGroup;

    private void LoadGroups(InvoiceSearchResult? keepExample = null)
    {
        _documents = _cache.GetAllCachedResults();
        var embeddings = _cache.GetEmbeddings(TextEmbeddingService.DefaultModel);
        var groups = SimilarGroupService.Build(_documents, embeddings);
        GroupList.ItemsSource = groups;

        EmptyText.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = embeddings.Count == 0
            ? $"Noch keine Embeddings des Modells \"{TextEmbeddingService.DefaultModel}\" gespeichert. *Neu klassifizieren* berechnet sie, wenn Ollama das Modell hat (ollama pull {TextEmbeddingService.DefaultModel})."
            : "Keine abweichend eingestuften Dokumente, die einem von Hand eingeordneten ähneln.";

        GroupList.SelectedItem = groups.FirstOrDefault(g => g.Example == keepExample) ?? groups.FirstOrDefault();
        if (GroupList.SelectedItem is null)
            ShowMembers(null);
    }

    private void OnGroupSelectionChanged(object sender, SelectionChangedEventArgs e) => ShowMembers(SelectedGroup);

    private void ShowMembers(SimilarGroup? group)
    {
        MemberList.ItemsSource = group?.Members;
        ClassifyAllButton.IsEnabled = group is not null;
        UpdateSelectionState();
    }

    private void OnMemberSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelectionState();

    private List<SimilarMember> SelectedMembers => [.. MemberList.SelectedItems.Cast<SimilarMember>()];

    /// <summary>The rule is proposed for the selected documents, or for the whole group if fewer than two are selected.</summary>
    private void UpdateSelectionState()
    {
        var group = SelectedGroup;
        ClassifySelectedButton.IsEnabled = group is not null && MemberList.SelectedItems.Count > 0;

        _ruleSuggestion = null;
        if (group is not null)
        {
            var selected = SelectedMembers;
            var members = selected.Count >= RuleSuggestionService.MinManualCount ? selected : [.. group.Members];
            _ruleSuggestion = SimilarGroupService.SuggestRule(group, members, _documents, _rules.GetAll(), TextOf);
        }

        RuleButton.IsEnabled = _ruleSuggestion is not null;
        RuleHintText.Text = group is null
            ? string.Empty
            : _ruleSuggestion is { } s
                ? $"Gemeinsamer Absender: {s.Pattern}" + (s.Collateral > 0 ? $"\nDie Regel träfe {s.Collateral} weitere(s) Dokument(e)." : string.Empty)
                : "Kein gemeinsamer Absender, der sich als Regel eignet.";
    }

    private string TextOf(InvoiceSearchResult d)
    {
        if (!_texts.TryGetValue(d, out var text))
            _texts[d] = text = _cache.GetDocumentText(d.AccountId, d.Folder, d.Uid, d.AttachmentName) ?? string.Empty;
        return text;
    }

    private void OnClassifyAllClick(object sender, RoutedEventArgs e)
    {
        if (SelectedGroup is { } group)
            Classify(group, group.Members);
    }

    private void OnClassifySelectedClick(object sender, RoutedEventArgs e)
    {
        if (SelectedGroup is { } group && SelectedMembers is { Count: > 0 } selected)
            Classify(group, selected);
    }

    private void Classify(SimilarGroup group, IReadOnlyList<SimilarMember> members)
    {
        var answer = MessageBox.Show(
            $"{members.Count} Dokument(e) von Hand als „{group.DecisionText}“ einordnen, wie das Vorbild \"{group.Example.AttachmentName}\"?\n" +
            "Das gilt auch für weitere Exemplare desselben Anhangs; Neu klassifizieren ändert sie danach nicht mehr.",
            "Wie Vorbild einordnen",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;

        var changed = SimilarGroupService.ClassifyLikeExample(_cache, group, members);
        DocumentsClassified?.Invoke(changed);
        StatusText.Text = $"{changed.Count} Dokument(e) als {group.DecisionText} eingeordnet.";
        LoadGroups(group.Example);
    }

    private void OnRuleClick(object sender, RoutedEventArgs e)
    {
        if (_ruleSuggestion is not { } suggestion)
            return;

        var prefilled = new ClassificationRule
        {
            Name = suggestion.RuleName,
            Pattern = suggestion.Pattern,
            Action = suggestion.Action
        };

        var dialog = new ClassificationRuleDialog(prefilled) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.ResultRule is not null)
        {
            _rules.Add(dialog.ResultRule);
            StatusText.Text = $"Regel \"{dialog.ResultRule.Name}\" angelegt. Sie greift bei der nächsten Suche und bei Neu klassifizieren.";
            UpdateSelectionState();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _rules.Dispose();
        _cache.Dispose();
        base.OnClosed(e);
    }
}
