using InvoiceSearch.CommandLine;

namespace InvoiceSearch.Tests.CommandLine;

public class HeadlessHostTests
{
    [Fact]
    public void WhenCodeAwaitsThenItContinuesOnTheCallingThread()
    {
        var before = 0;
        var after = 0;
        var result = 0;
        var thread = new Thread(() =>
        {
            before = Environment.CurrentManagedThreadId;
            result = HeadlessHost.RunOnThisThread(async () =>
            {
                await Task.Delay(10);
                await Task.Run(() => { });
                after = Environment.CurrentManagedThreadId;
                return 42;
            });
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        Assert.Equal(42, result);
        Assert.Equal(before, after);
    }

    [Fact]
    public void WhenCodeFailsThenOriginalExceptionIsThrown()
    {
        Assert.Throws<InvalidOperationException>(() => HeadlessHost.RunOnThisThread<int>(async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException();
        }));
    }
}
