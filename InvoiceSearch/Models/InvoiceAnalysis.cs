using System.Text.Json.Serialization;

namespace InvoiceSearch.Models;

/// <summary>
/// Represents the structured invoice analysis result returned by the LLM. The converters read the model's answer
/// leniently: an unusable field becomes <c>null</c> and the rest of the analysis is kept.
/// </summary>
public sealed record InvoiceAnalysis(
    [property: JsonPropertyName("isInvoice"), JsonConverter(typeof(LenientBooleanConverter))] bool IsInvoice,
    [property: JsonPropertyName("amount"), JsonConverter(typeof(LenientAmountConverter))] decimal? Amount,
    [property: JsonPropertyName("invoiceDate"), JsonConverter(typeof(LenientInvoiceDateConverter))] string? InvoiceDate,
    [property: JsonPropertyName("issuer"), JsonConverter(typeof(LenientIssuerConverter))] string? Issuer,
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

    /// <summary>
    /// The model returned an issuer that does not occur in the document text; it may be invented.
    /// </summary>
    [JsonIgnore]
    public bool IsIssuerUncertain { get; init; }

    /// <summary>
    /// The model returned an invoice number that does not occur in the document text; it may be invented.
    /// </summary>
    [JsonIgnore]
    public bool IsInvoiceNumberUncertain { get; init; }
}
