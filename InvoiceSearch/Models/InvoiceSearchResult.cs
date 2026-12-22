namespace InvoiceSearch.Models;

/// <summary>
/// Display DTO for the DataGrid representing a cached document (invoice or not).
/// </summary>
public sealed record InvoiceSearchResult
{
    public int AccountId { get; init; }
    public string Folder { get; init; } = EmailAccount.DefaultFolder;
    public uint Uid { get; init; }
    public string From { get; init; } = string.Empty;
    public DateTime ReceivedDate { get; init; }
    public string Subject { get; init; } = string.Empty;
    public string AttachmentName { get; init; } = string.Empty;
    public decimal? InvoiceAmount { get; init; }
    public string? InvoiceDate { get; init; }
    public string? InvoiceIssuer { get; init; }
    public string? InvoiceNumber { get; init; }
    public bool IsExcluded { get; init; }
    public DateTime? ExportedDate { get; init; }
    public string? MatchedRule { get; init; }
    public bool IsInvoice { get; init; } = true;
    public bool ClassifiedManually { get; init; }
    public string DocumentText { get; init; } = string.Empty;
}
