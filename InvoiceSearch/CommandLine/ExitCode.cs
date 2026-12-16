namespace InvoiceSearch.CommandLine;

/// <summary>
/// Exit codes of a run without a window; documented in the README, so the values must not change.
/// </summary>
public enum ExitCode
{
    Success = 0,

    /// <summary>The run finished, but accounts or folders were not searched, attachments not checked or exports failed.</summary>
    PartialFailure = 1,

    Aborted = 2,

    InvalidArguments = 3
}
