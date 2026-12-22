using System.Text.Json.Serialization;

namespace InvoiceSearch.Models;

/// <summary>
/// Represents the structured invoice analysis result returned by the LLM.
/// </summary>
public sealed record InvoiceAnalysis(
    [property: JsonPropertyName("isInvoice")] bool IsInvoice,
    [property: JsonPropertyName("amount"), JsonConverter(typeof(LenientAmountConverter))] decimal? Amount,
    [property: JsonPropertyName("invoiceDate")] string? InvoiceDate,
    [property: JsonPropertyName("issuer")] string? Issuer,
    [property: JsonPropertyName("invoiceNumber"), JsonConverter(typeof(LenientInvoiceNumberConverter))] string? InvoiceNumber = null)
{
    /// <summary>
    /// Name of the classification rule that decided the result, or <c>null</c> if the model decided.
    /// </summary>
    [JsonIgnore]
    public string? MatchedRule { get; init; }

    /// <summary>
    /// The model returned an amount that does not occur in the document text; it may be invented.
    /// </summary>
    [JsonIgnore]
    public bool IsAmountUncertain { get; init; }
}
