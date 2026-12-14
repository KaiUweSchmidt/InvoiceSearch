namespace InvoiceSearch.Services;

/// <summary>
/// The classifier could not be reached or did not answer in time. Unlike an error in a single
/// document this aborts the search, so that no email is counted as processed without being checked.
/// </summary>
public sealed class ClassifierUnavailableException(Exception innerException)
    : Exception("Der Klassifizierer ist nicht erreichbar oder antwortet nicht.", innerException);
