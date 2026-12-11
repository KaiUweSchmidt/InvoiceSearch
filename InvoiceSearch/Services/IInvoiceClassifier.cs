using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// Classifies document text as invoice or non-invoice.
/// </summary>
public interface IInvoiceClassifier
{
    /// <summary>
    /// Returns the analysis, or <c>null</c> if the document text is empty or the answer is unusable.
    /// Throws if the classifier itself is unavailable (e.g. <see cref="System.Net.Http.HttpRequestException"/>
    /// or a timeout).
    /// </summary>
    Task<InvoiceAnalysis?> AnalyzeDocumentAsync(
        ClassificationInput input,
        IReadOnlyList<ClassificationRule>? customRules,
        CancellationToken cancellationToken);
}
