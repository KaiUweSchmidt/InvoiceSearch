using System.Security.Cryptography;

namespace InvoiceSearch.Models;

/// <summary>
/// Represents a cached email attachment with extracted text, raw data, and classification results.
/// </summary>
public sealed record CachedDocument
{
    public int AccountId { get; init; }
    public string Folder { get; init; } = EmailAccount.DefaultFolder;
    public uint Uid { get; init; }
    public string AttachmentName { get; init; } = string.Empty;
    public string DocumentText { get; init; } = string.Empty;
    public byte[] AttachmentData { get; init; } = [];
    public string From { get; init; } = string.Empty;
    public DateTime ReceivedDate { get; init; }
    public string Subject { get; init; } = string.Empty;
    public decimal? InvoiceAmount { get; init; }
    public bool IsAmountUncertain { get; init; }
    public string? InvoiceDate { get; init; }
    public string? InvoiceIssuer { get; init; }
    public bool IsIssuerUncertain { get; init; }
    public string? InvoiceNumber { get; init; }
    public bool IsInvoiceNumberUncertain { get; init; }
    public bool IsExcluded { get; init; }
    public DateTime? ExportedDate { get; init; }
    public string? MatchedRule { get; init; }
    public bool IsInvoice { get; init; } = true;
    public bool ClassifiedManually { get; init; }

    /// <summary>Embedding of <see cref="DocumentText"/>, <c>null</c> if none was computed.</summary>
    public float[]? Embedding { get; init; }

    public string? EmbeddingModel { get; init; }

    /// <summary>
    /// Converts this cached document to a display DTO for the DataGrid.
    /// </summary>
    public InvoiceSearchResult ToSearchResult() => new()
    {
        AccountId = AccountId,
        Folder = Folder,
        Uid = Uid,
        From = From,
        ReceivedDate = ReceivedDate,
        Subject = Subject,
        AttachmentName = AttachmentName,
        InvoiceAmount = InvoiceAmount,
        IsAmountUncertain = IsAmountUncertain,
        InvoiceDate = InvoiceDate,
        InvoiceIssuer = InvoiceIssuer,
        IsIssuerUncertain = IsIssuerUncertain,
        InvoiceNumber = InvoiceNumber,
        IsInvoiceNumberUncertain = IsInvoiceNumberUncertain,
        IsExcluded = IsExcluded,
        ExportedDate = ExportedDate,
        MatchedRule = MatchedRule,
        IsInvoice = IsInvoice,
        ClassifiedManually = ClassifiedManually,
        DocumentText = DocumentText,
        ContentHash = ComputeContentHash(AttachmentData)
    };

    /// <summary>
    /// Computes the hash that identifies the same attachment content across accounts, folders and emails.
    /// Empty content has no hash, because documents without cached data cannot be told apart.
    /// </summary>
    public static string? ComputeContentHash(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.Length == 0 ? null : Convert.ToHexStringLower(SHA256.HashData(data));
    }
}
