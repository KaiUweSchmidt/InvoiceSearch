using System.IO;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public sealed class RunLockTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "InvoiceSearchTests", Guid.NewGuid().ToString("N"));

    private string LockPath => Path.Combine(_directory, "run.lock");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void WhenLockIsHeldThenSecondRunGetsNone()
    {
        using var first = RunLock.TryAcquire(LockPath);

        Assert.NotNull(first);
        Assert.Null(RunLock.TryAcquire(LockPath));
    }

    [Fact]
    public void WhenLockIsReleasedThenNextRunGetsIt()
    {
        RunLock.TryAcquire(LockPath)!.Dispose();

        using var next = RunLock.TryAcquire(LockPath);

        Assert.NotNull(next);
    }
}
