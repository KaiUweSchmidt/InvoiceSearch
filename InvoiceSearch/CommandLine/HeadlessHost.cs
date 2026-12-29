using System.IO;
using System.Text;
using System.Windows.Threading;
using InvoiceSearch.Data;
using InvoiceSearch.Services;

namespace InvoiceSearch.CommandLine;

/// <summary>
/// Entry point for runs without a window, shared by the app and the console program.
/// </summary>
public static class HeadlessHost
{
    /// <summary>
    /// Runs to completion. Must be called on an STA thread because of Outlook.
    /// </summary>
    public static ExitCode Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch (IOException)
        {
            // No console, e.g. the app started by the task scheduler.
        }

        var log = new RunLog(RunLog.DefaultDirectory, Console.Out);

        if (!CommandLineOptions.TryParse(args, out var options, out var error))
        {
            log.Write($"Ungültige Argumente: {error}");
            Console.Out.WriteLine();
            Console.Out.WriteLine(CommandLineOptions.HelpText);
            return ExitCode.InvalidArguments;
        }

        if (options.Help)
        {
            Console.Out.WriteLine(CommandLineOptions.HelpText);
            return ExitCode.Success;
        }

        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += onCancel;

        try
        {
            var exitCode = RunOnThisThread(() => RunAsync(options, log, cancellation.Token));
            log.Write($"Beendet mit Exitcode {(int)exitCode}.");
            return exitCode;
        }
        catch (Exception ex)
        {
            log.Write($"Abbruch: {ex.GetType().Name}: {ex.Message}");
            return ExitCode.Aborted;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }

    /// <summary>
    /// Runs asynchronous code with all continuations on the calling thread, as in a window: an Outlook
    /// session must stay on the thread that opened it.
    /// </summary>
    public static T RunOnThisThread<T>(Func<Task<T>> run)
    {
        ArgumentNullException.ThrowIfNull(run);

        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var task = run();
            if (!task.IsCompleted)
            {
                var frame = new DispatcherFrame();
                task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
            }

            return task.GetAwaiter().GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static async Task<ExitCode> RunAsync(CommandLineOptions options, RunLog log, CancellationToken cancellationToken)
    {
        using var runLock = RunLock.TryAcquire(RunLock.DefaultPath);
        if (runLock is null)
        {
            log.Write($"Abbruch: {RunLock.BusyMessage}");
            return ExitCode.Aborted;
        }

        using var accounts = new AccountRepository();
        using var cache = new DocumentCacheRepository();
        using var rules = new ClassificationRuleRepository();

        var runner = new HeadlessRunner(
            accounts,
            cache,
            rules,
            new ClassificationService(progress: new SynchronousProgress(log.Write)),
            account => MailAccountSession.Open(account, accounts, cache),
            new AppSettingsService().Load().ExportPath,
            log,
            new TextEmbeddingService(progress: new SynchronousProgress(log.Write)));
        return await runner.RunAsync(options, cancellationToken);
    }
}
