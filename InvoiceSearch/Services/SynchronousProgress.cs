namespace InvoiceSearch.Services;

/// <summary>
/// Reports on the calling thread. <see cref="Progress{T}"/> posts instead, so a late message could
/// overwrite the final result of a run.
/// </summary>
public sealed class SynchronousProgress(Action<string> report) : IProgress<string>
{
    public void Report(string value) => report(value);
}
