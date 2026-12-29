using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using InvoiceSearch.Models;

namespace InvoiceSearch.Services;

/// <summary>
/// Communicates with a local Ollama instance to classify document text as invoices.
/// </summary>
public sealed class ClassificationService : IInvoiceClassifier
{
    private static readonly HttpClient s_httpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    private const string DefaultEndpoint = "http://localhost:11434/api/generate";
    private const string DefaultModel = "llama3";

    private static readonly string s_systemPrompt = """
        You are a document analyst. Analyze the following document text.
        Determine whether it is an invoice (Rechnung). The document may be in any language (German, English, or other).
        If it is an invoice, extract the total gross amount, the invoice date, the issuer (company or person who issued the invoice) and the invoice number.

        The following document types are explicitly NOT invoices and must be classified as non-invoices:
        - Gehaltsabrechnungen (payslips, salary statements)
        - Lohnabrechnungen (wage statements)
        - Versicherungsbescheide (insurance notices, policy documents)
        - Beitragsrechnungen von Versicherungen (insurance premium notices)
        - Angebote (quotes, offers, proposals)
        - Kostenvoranschläge (cost estimates)
        - Kontoauszüge (bank statements, account statements)
        - Steuerbescheide (tax assessments, tax notices)
        - Mahnungen (payment reminders, dunning letters)
        - Lieferscheine (delivery notes, packing slips)
        - Gutschriften (credit notes, refunds)
        - Werbung und Newsletter (advertisements, newsletters, marketing materials)
        - Verträge (contracts, agreements)
        - Bestellbestätigungen (order confirmations)
        - Versandbestätigungen (shipping confirmations, tracking notices)
        - Allgemeine Geschäftsbedingungen (terms and conditions)
        - Spendenquittungen (donation receipts)
        - Mitgliedsbeiträge (membership fees without invoice character)
        - Lohnsteuerbescheinigungen (wage tax certificates)

        Respond ONLY with a JSON object, no additional text.

        Format for an invoice (the values in angle brackets are placeholders: replace each with the value from the document text):
        {"isInvoice": true, "amount": <total amount as number>, "invoiceDate": "<yyyy-MM-dd>", "issuer": "<issuer name>", "invoiceNumber": "<invoice number>"}

        Format for a non-invoice:
        {"isInvoice": false, "amount": null, "invoiceDate": null, "issuer": null, "invoiceNumber": null}

        Rules:
        - "amount" must be a number (decimal), not a string.
        - "invoiceDate" must be in ISO 8601 format (yyyy-MM-dd).
        - Numeric dates in German documents are day/month/year, whether written with "." or "/":
          "Belegdatum 09/11/2026" and "09.11.2026" both mean 9 November 2026, so "invoiceDate" is "2026-11-09".
          Read a slash date as month/day/year only in US English documents.
        - "issuer" is the company or person name that issued/sent the invoice.
        - "amount" is the total this invoice charges (Rechnungsbetrag, Gesamtbetrag, zu zahlender Betrag), gross including tax if available.
          Ignore prices for later periods, recurring or future charges, e.g. the regular price after a free trial:
          an invoice over 0.00 has the amount 0.
        - "amount" must be written in the document text. Never invent, estimate or calculate it; use null if no total is stated.
        - "invoiceNumber" is the number the issuer assigned to the invoice (Rechnungsnummer, Rechnungs-Nr., Invoice No.),
          copied exactly as a string. Not a customer number, order number or tax ID. Use null if there is none.
        """;

    private readonly HttpClient _httpClient;
    private readonly string _endpoint;
    private readonly string _model;
    private readonly IReadOnlyList<TimeSpan> _retryDelays;
    private readonly IProgress<string>? _progress;

    /// <param name="progress">Receives a message before a failed request is repeated.</param>
    public ClassificationService(
        string endpoint = DefaultEndpoint, string model = DefaultModel, IProgress<string>? progress = null)
        : this(s_httpClient, endpoint, model, progress: progress)
    {
    }

    /// <param name="retryDelays">Pauses before repeating a failed request; <c>null</c> for the defaults.</param>
    public ClassificationService(
        HttpClient httpClient,
        string endpoint = DefaultEndpoint,
        string model = DefaultModel,
        IReadOnlyList<TimeSpan>? retryDelays = null,
        IProgress<string>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _endpoint = endpoint;
        _model = model;
        _retryDelays = retryDelays ?? OllamaRetry.DefaultDelays;
        _progress = progress;
    }

    /// <summary>
    /// Sends extracted document text to the LLM for invoice classification.
    /// Returns <c>null</c> if the response cannot be parsed.
    /// </summary>
    public Task<InvoiceAnalysis?> AnalyzeDocumentTextAsync(
        string documentText,
        IReadOnlyList<ClassificationRule>? customRules = null,
        CancellationToken cancellationToken = default)
        => AnalyzeDocumentAsync(new ClassificationInput(documentText), customRules, cancellationToken);

    /// <summary>
    /// Classifies a document. User rules are applied first: a matching Exclude rule rejects the
    /// document without asking the LLM, a matching Include rule forces an invoice and the LLM only
    /// extracts amount, date, issuer and invoice number. An e-invoice (UBL or CII XML, as document text or embedded in a
    /// ZUGFeRD/Factur-X PDF) is read directly instead of asking the LLM. Without a matching rule the e-invoice or the LLM decides.
    /// Returns <c>null</c> if the document text is empty (and no e-invoice is embedded) or the response cannot be parsed.
    /// HTTP errors and timeouts are thrown (<see cref="HttpRequestException"/>, <see cref="TaskCanceledException"/>),
    /// passing HTTP errors only after the repetitions of <see cref="OllamaRetry"/>.
    /// </summary>
    public async Task<InvoiceAnalysis?> AnalyzeDocumentAsync(
        ClassificationInput input,
        IReadOnlyList<ClassificationRule>? customRules = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var embedded = EInvoiceReader.TryRead(input.EmbeddedEInvoice);
        if (embedded is null && string.IsNullOrWhiteSpace(input.DocumentText))
            return null;

        var matchedRule = ClassificationRuleMatcher.FindMatch(customRules, input);
        if (matchedRule?.Action == ClassificationRuleMatcher.ExcludeAction)
            return new InvoiceAnalysis(false, null, null, null) { MatchedRule = matchedRule.Name };

        var analysis = embedded ?? EInvoiceReader.TryRead(input.DocumentText);
        if (analysis is not null && matchedRule is null)
            return analysis;

        analysis ??= await QueryModelAsync(input, customRules, forceInvoice: matchedRule is not null, cancellationToken);

        if (matchedRule is null)
            return analysis is not null && input.SimilarDecision is { } similar
                ? analysis with { MatchedRule = similar.LabelFor(analysis.IsInvoice) }
                : analysis;

        return (analysis ?? new InvoiceAnalysis(true, null, null, null)) with
        {
            IsInvoice = true,
            MatchedRule = matchedRule.Name
        };
    }

    private async Task<InvoiceAnalysis?> QueryModelAsync(
        ClassificationInput input,
        IReadOnlyList<ClassificationRule>? customRules,
        bool forceInvoice,
        CancellationToken cancellationToken)
    {
        var documentText = input.DocumentText;
        var promptBuilder = new StringBuilder(s_systemPrompt);

        if (customRules is { Count: > 0 })
        {
            promptBuilder.AppendLine();
            promptBuilder.AppendLine("Additional user-defined classification rules:");
            foreach (var rule in customRules)
            {
                promptBuilder.AppendLine($"- {rule.Action}: documents matching \"{rule.Pattern}\" ({rule.Name})");
            }
        }

        if (forceInvoice)
        {
            promptBuilder.AppendLine();
            promptBuilder.AppendLine("A user-defined rule has confirmed that this document is an invoice. Extract amount, invoiceDate, issuer and invoiceNumber.");
        }
        else if (input.SimilarDecision is { } similar)
        {
            promptBuilder.AppendLine();
            promptBuilder.AppendLine(SimilarDecisionHint(similar));
        }

        promptBuilder.AppendLine();
        promptBuilder.Append($"Dokumenttext:\n---\n{ShortenForModel(documentText)}\n---");

        var request = new OllamaRequest
        {
            Model = _model,
            Prompt = promptBuilder.ToString(),
            Stream = false,
            Format = "json",
            Options = new OllamaOptions { ContextLength = ContextWindowTokens }
        };

        var json = JsonSerializer.Serialize(request);
        // A content per attempt: nothing then depends on whether it can be sent a second time.
        async Task<HttpResponseMessage> PostAsync()
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            return await _httpClient.PostAsync(_endpoint, content, cancellationToken);
        }

        using var response = await OllamaRetry.SendAsync(PostAsync, _retryDelays, _progress, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var ollamaResponse = await JsonSerializer.DeserializeAsync<OllamaResponse>(stream, cancellationToken: cancellationToken);

        if (string.IsNullOrWhiteSpace(ollamaResponse?.Response))
            return null;

        try
        {
            var analysis = JsonSerializer.Deserialize<InvoiceAnalysis>(StripCodeFence(ollamaResponse.Response));
            return analysis is null ? null : CheckAnswer(analysis, documentText, input.ReceivedDate);
        }
        catch (JsonException)
        {
            // An unusable answer concerns this document only; the caller counts it as not checked.
            return null;
        }
    }

    /// <summary>
    /// Checks the model's answer against the document text: a swapped date is repaired (with the email's receipt as
    /// a hint, see <see cref="InvoiceDateCorrector"/>) and an amount, issuer or
    /// invoice number that does not occur in the text is marked as uncertain. An amount that does not occur in the
    /// text and is a stock answer (see <see cref="s_stockAmounts"/>) is dropped. Types, placeholders and text are
    /// already cleaned while reading (see the converters of <see cref="InvoiceAnalysis"/>).
    /// </summary>
    private static InvoiceAnalysis CheckAnswer(InvoiceAnalysis analysis, string documentText, DateTime? receivedDate)
    {
        var amountFound = analysis.Amount is not { } amount || InvoiceAmountVerifier.OccursIn(amount, documentText);
        var dropAmount = !amountFound && s_stockAmounts.Contains(analysis.Amount!.Value);
        return analysis with
        {
            Amount = dropAmount ? null : analysis.Amount,
            InvoiceDate = InvoiceDateCorrector.Correct(analysis.InvoiceDate, documentText, receivedDate),
            IsAmountUncertain = !amountFound && !dropAmount,
            IsIssuerUncertain = analysis.Issuer is { } issuer && !InvoiceFieldVerifier.IssuerOccursIn(issuer, documentText),
            IsInvoiceNumberUncertain = analysis.InvoiceNumber is { } number
                && !InvoiceFieldVerifier.InvoiceNumberOccursIn(number, documentText)
        };
    }

    /// <summary>
    /// A hint, not an order: on the reference data of issue #83 taking over the manual decision would have excluded
    /// invoices whose text is nearly the same as that of a document classified by hand as non-invoice. The
    /// attachment name of the example stays out of the prompt, it comes from an arbitrary sender.
    /// </summary>
    private static string SimilarDecisionHint(SimilarDecision similar) =>
        $"Hint from the user's own decisions: a document very similar to this one (similarity {similar.Percent} %) "
        + $"was classified by the user by hand as {(similar.IsInvoice ? "an invoice" : "NOT an invoice")}. "
        + $"Classify this document the same way unless its text clearly shows that it is {(similar.IsInvoice ? "not an invoice" : "an invoice")}.";

    /// <summary>
    /// Amounts llama3 answers when the document states none: 123.45 from the example of earlier prompt versions
    /// (still returned with the current prompt) and 0. Without a match in the text they carry no information.
    /// </summary>
    private static readonly HashSet<decimal> s_stockAmounts = [123.45m, 0m];

    /// <summary>
    /// Context window of llama3 in tokens. Requested explicitly because Ollama's default may be smaller and then
    /// drops the start of the prompt, i.e. the instructions.
    /// </summary>
    private const int ContextWindowTokens = 8192;

    /// <summary>
    /// Maximum number of document characters sent to the model. The instructions take about 1,000 tokens of the
    /// <see cref="ContextWindowTokens"/>; at 2.5 characters per token (numbers and tables tokenize badly) 12,000
    /// characters leave room for rules and the answer. Longer texts made Ollama slow up to the HTTP timeout.
    /// </summary>
    public const int MaxModelTextLength = 12_000;

    /// <summary>
    /// Characters kept from the end of a shortened text: the totals are often at the bottom of an invoice.
    /// The rest of <see cref="MaxModelTextLength"/> is taken from the start (issuer, number, date).
    /// </summary>
    public const int ModelTextTailLength = 3_000;

    /// <summary>
    /// Shortens a document text for the model prompt: keeps the start and the end and replaces the middle with a
    /// visible marker. Cuts are moved to a nearby line break so that no amount is split. Texts up to
    /// <see cref="MaxModelTextLength"/> characters are returned unchanged. Only the prompt is shortened; rules and
    /// the answer check use the full text.
    /// </summary>
    public static string ShortenForModel(string documentText)
    {
        if (documentText.Length <= MaxModelTextLength)
            return documentText;

        const int headLength = MaxModelTextLength - ModelTextTailLength;
        var headEnd = documentText.LastIndexOf('\n', headLength - 1, headLength / 2);
        if (headEnd < 0)
            headEnd = AvoidSplitSurrogate(documentText, headLength);

        var tailStart = documentText.Length - ModelTextTailLength;
        var lineStart = documentText.IndexOf('\n', tailStart, ModelTextTailLength / 2);
        tailStart = lineStart >= 0 ? lineStart + 1 : AvoidSplitSurrogate(documentText, tailStart);

        var omitted = tailStart - headEnd;
        return $"{documentText[..headEnd]}\n[... {omitted} characters of the document omitted ...]\n{documentText[tailStart..]}";
    }

    private static int AvoidSplitSurrogate(string text, int index)
        => char.IsLowSurrogate(text[index]) ? index - 1 : index;

    /// <summary>
    /// Models sometimes wrap the JSON in a markdown code block despite the JSON format request.
    /// </summary>
    internal static string StripCodeFence(string answer)
    {
        var trimmed = answer.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
            return trimmed;

        var start = trimmed.IndexOf('\n') + 1;
        var end = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        return start > 0 && end >= start ? trimmed[start..end].Trim() : trimmed;
    }

    private sealed record OllamaRequest
    {
        [JsonPropertyName("model")]
        public required string Model { get; init; }

        [JsonPropertyName("prompt")]
        public required string Prompt { get; init; }

        [JsonPropertyName("stream")]
        public bool Stream { get; init; }

        [JsonPropertyName("format")]
        public string Format { get; init; } = "json";

        [JsonPropertyName("options")]
        public required OllamaOptions Options { get; init; }
    }

    private sealed record OllamaOptions
    {
        [JsonPropertyName("num_ctx")]
        public int ContextLength { get; init; }
    }

    private sealed record OllamaResponse(
        [property: JsonPropertyName("response")] string? Response,
        [property: JsonPropertyName("done")] bool Done);
}
