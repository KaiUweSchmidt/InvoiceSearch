using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class UidFilterTests
{
    [Fact]
    public void WhenNoLastUidThenAllItemsAreKept()
    {
        uint[] uids = [3, 5, 9];

        Assert.Equal(uids, UidFilter.OnlyNewer(uids, uid => uid, null));
    }

    [Fact]
    public void WhenServerReturnsHighestMessageBelowLastUidThenItIsDropped()
    {
        // IMAP answers "11:*" with the highest message (UID 8) when nothing newer exists.
        uint[] answer = [8];

        Assert.Empty(UidFilter.OnlyNewer(answer, uid => uid, 10));
    }

    [Fact]
    public void WhenItemHasLastUidThenItIsDropped()
    {
        uint[] uids = [10, 11, 12];

        Assert.Equal<uint>([11, 12], UidFilter.OnlyNewer(uids, uid => uid, 10));
    }
}
