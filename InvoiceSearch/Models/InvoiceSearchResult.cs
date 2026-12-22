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

    /// <summary>SHA-256 of the attachment content; <c>null</c> if no content is cached.</summary>
    public string? ContentHash { get; init; }

    /// <summary>Number of cached documents with the same content, this one included.</summary>
    public int CopyCount { get; init; } = 1;

    /// <summary>Another copy of the same content was received earlier and counts as the original.</summary>
    public bool IsDuplicate { get; init; }

    /// <summary>Display text for the duplicate column, empty for unique content.</summary>
    public string CopiesText => CopyCount <= 1 ? string.Empty : IsDuplicate ? $"Dublette ({CopyCount}×)" : $"Original ({CopyCount}×)";

    /// <summary>Whether <paramref name="other"/> is this document or another copy of its content.</summary>
    public bool IsCopyOf(InvoiceSearchResult other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return (ContentHash is not null && ContentHash == other.ContentHash)
            || (AccountId == other.AccountId && Folder == other.Folder && Uid == other.Uid && AttachmentName == other.AttachmentName);
    }
}
