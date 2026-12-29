using System.Net;
using System.Net.Http;

namespace InvoiceSearch.Services;

/// <summary>
/// Repeats a request to Ollama after a passing failure, e.g. a crashed model runner that Ollama restarts within
/// seconds. A timeout of the HttpClient is not repeated: it already took minutes, and a hanging model would only be
/// waited for again.
/// </summary>
internal static class OllamaRetry
{
    /// <summary>Pauses before the repetitions; their number is the number of repetitions.</summary>
    public static IReadOnlyList<TimeSpan> DefaultDelays { get; } = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];

    /// <summary>
    /// Returns the response of the last attempt, successful or not. <paramref name="send"/> is called once per attempt.
    /// </summary>
    public static async Task<HttpResponseMessage> SendAsync(
        Func<Task<HttpResponseMessage>> send,
        IReadOnlyList<TimeSpan> delays,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            string problem;
            try
            {
                var response = await send();
                if (attempt >= delays.Count || !IsPassing(response.StatusCode))
                    return response;

                problem = $"Ollama antwortet mit {(int)response.StatusCode}";
                response.Dispose();
            }
            catch (HttpRequestException ex) when (ex.StatusCode is null && attempt < delays.Count)
            {
                problem = "Verbindung zu Ollama fehlgeschlagen";
            }

            progress?.Report($"{problem}, neuer Versuch in {delays[attempt].TotalSeconds:0} s …");
            await Task.Delay(delays[attempt], cancellationToken);
        }
    }

    private static bool IsPassing(HttpStatusCode status) => status
        is HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable;
}
