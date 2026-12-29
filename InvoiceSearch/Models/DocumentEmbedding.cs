namespace InvoiceSearch.Models;

/// <summary>
/// Embedding of a document text together with the model that computed it.
/// </summary>
public sealed record DocumentEmbedding(string Model, float[] Vector);

/// <summary>
/// The stored embedding of a cached document, identified by its key.
/// </summary>
public sealed record StoredEmbedding(int AccountId, string Folder, uint Uid, string AttachmentName, float[] Vector);

/// <summary>
/// A document classified by hand, as stored in the cache.
/// </summary>
public sealed record ManualDecision(
    int AccountId,
    string Folder,
    uint Uid,
    string AttachmentName,
    bool IsInvoice,
    string? ContentHash,
    string DocumentText,
    DocumentEmbedding? Embedding);
