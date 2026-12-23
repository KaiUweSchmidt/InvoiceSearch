using System.Globalization;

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

    /// <summary>The model's amount does not occur in the document text; it may be invented.</summary>
    public bool IsAmountUncertain { get; init; }

    /// <summary>Warning sign appended to an uncertain amount in the overview, empty otherwise.</summary>
    public string AmountWarning => IsAmountUncertain ? " ⚠" : string.Empty;

    public string? InvoiceDate { get; init; }
    public string? InvoiceIssuer { get; init; }

    /// <summary>The model's issuer does not occur in the document text; it may be invented.</summary>
    public bool IsIssuerUncertain { get; init; }

    /// <summary>Display text for the issuer column, with a warning sign for an uncertain issuer.</summary>
    public string? InvoiceIssuerText => IsIssuerUncertain ? $"{InvoiceIssuer} ⚠" : InvoiceIssuer;

    public string? InvoiceNumber { get; init; }

    /// <summary>The model's invoice number does not occur in the document text; it may be invented.</summary>
    public bool IsInvoiceNumberUncertain { get; init; }

    /// <summary>Display text for the invoice number column, with a warning sign for an uncertain number.</summary>
    public string? InvoiceNumberText => IsInvoiceNumberUncertain ? $"{InvoiceNumber} ⚠" : InvoiceNumber;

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

    /// <summary>Days an invoice date may lie after the email's receipt before it counts as implausible.</summary>
    public const int InvoiceDateToleranceDays = 7;

    /// <summary>
    /// An invoice cannot be dated well after the email that brought it; such a date was most likely misread
    /// (e.g. day and month swapped).
    /// </summary>
    public bool IsInvoiceDateImplausible => IsDateImplausible(InvoiceDate, ReceivedDate);

    /// <summary>The check behind <see cref="IsInvoiceDateImplausible"/> for an invoice date (yyyy-MM-dd) and the receipt of its email.</summary>
    public static bool IsDateImplausible(string? invoiceDate, DateTime receivedDate)
        => DateOnly.TryParseExact(invoiceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            && receivedDate != DateTime.MinValue
            && date > DateOnly.FromDateTime(receivedDate).AddDays(InvoiceDateToleranceDays);

    /// <summary>Display text for the invoice date column (dd.MM.yyyy), with a warning sign for an implausible date.</summary>
    public string? InvoiceDateText
    {
        get
        {
            var text = DateOnly.TryParseExact(InvoiceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
                : InvoiceDate;
            return IsInvoiceDateImplausible ? $"{text} ⚠" : text;
        }
    }

    /// <summary>Whether <paramref name="other"/> is this document or another copy of its content.</summary>
    public bool IsCopyOf(InvoiceSearchResult other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return (ContentHash is not null && ContentHash == other.ContentHash)
            || (AccountId == other.AccountId && Folder == other.Folder && Uid == other.Uid && AttachmentName == other.AttachmentName);
    }
}
