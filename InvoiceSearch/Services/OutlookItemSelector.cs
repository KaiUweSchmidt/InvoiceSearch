namespace InvoiceSearch.Services;

/// <summary>
/// An Outlook item to process together with its number in the cache.
/// </summary>
public sealed record OutlookItemToProcess(OutlookItemRow Row, uint Uid);

/// <summary>
/// The result of <see cref="OutlookItemSelector.Select"/>: the items to process in number order and
/// the numbers assigned to items seen for the first time, which must be stored before processing.
/// </summary>
public sealed record OutlookItemSelection(
    IReadOnlyList<OutlookItemToProcess> Items,
    IReadOnlyList<KeyValuePair<string, uint>> NewAssignments);

/// <summary>
/// Decides which Outlook items of a folder are new. Outlook items have no IMAP UID, so every item gets a
/// number when first seen. Items up to the last completed number are done; items with a higher number
/// were started but not completed (e.g. after an Ollama outage) and are processed again.
/// </summary>
public static class OutlookItemSelector
{
    public static OutlookItemSelection Select(
        IEnumerable<OutlookItemRow> rows,
        IReadOnlyDictionary<string, uint> knownUids,
        uint? lastCompletedUid)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(knownUids);

        var mailRows = rows
            .Where(r => !string.IsNullOrEmpty(r.EntryId) && IsMail(r.MessageClass))
            .DistinctBy(r => r.EntryId, StringComparer.Ordinal)
            .ToList();

        var items = new List<OutlookItemToProcess>();
        foreach (var row in mailRows)
        {
            if (knownUids.TryGetValue(row.EntryId, out var uid) && (!lastCompletedUid.HasValue || uid > lastCompletedUid.Value))
                items.Add(new OutlookItemToProcess(row, uid));
        }

        var nextUid = Math.Max(knownUids.Count == 0 ? 0 : knownUids.Values.Max(), lastCompletedUid ?? 0) + 1;
        var assignments = new List<KeyValuePair<string, uint>>();
        foreach (var row in mailRows
                     .Where(r => !knownUids.ContainsKey(r.EntryId))
                     .OrderBy(r => r.ReceivedTime)
                     .ThenBy(r => r.EntryId, StringComparer.Ordinal))
        {
            assignments.Add(new(row.EntryId, nextUid));
            items.Add(new OutlookItemToProcess(row, nextUid));
            nextUid++;
        }

        return new OutlookItemSelection([.. items.OrderBy(i => i.Uid)], assignments);
    }

    /// <summary>
    /// Emails, including signed and encrypted ones; no appointments, meeting requests, reports or contacts.
    /// </summary>
    public static bool IsMail(string? messageClass) =>
        messageClass is not null &&
        (messageClass.Equals("IPM.Note", StringComparison.OrdinalIgnoreCase)
         || messageClass.StartsWith("IPM.Note.", StringComparison.OrdinalIgnoreCase));
}
