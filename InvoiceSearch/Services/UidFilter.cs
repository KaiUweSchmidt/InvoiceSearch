namespace InvoiceSearch.Services;

/// <summary>
/// Filters fetched emails by UID.
/// </summary>
public static class UidFilter
{
    /// <summary>
    /// Keeps only items with a UID above <paramref name="lastUid"/> (all items if it is <c>null</c>).
    /// An IMAP range <c>n:*</c> always contains the highest message, even if its UID is below <c>n</c>,
    /// so a server answer must be filtered again on the client.
    /// </summary>
    public static IEnumerable<T> OnlyNewer<T>(IEnumerable<T> items, Func<T, uint> uidOf, uint? lastUid)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(uidOf);

        return lastUid.HasValue ? items.Where(item => uidOf(item) > lastUid.Value) : items;
    }
}
