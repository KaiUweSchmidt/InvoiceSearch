namespace InvoiceSearch.Services;

/// <summary>
/// Folder rules for Outlook profiles, independent of Outlook itself.
/// </summary>
public static class OutlookFolders
{
    /// <summary>
    /// Indicates whether <paramref name="path"/> is <paramref name="root"/> or one of its subfolders.
    /// </summary>
    public static bool IsInSubtree(string path, string root)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(root);

        var normalizedRoot = root.TrimEnd('\\');
        return string.Equals(path, normalizedRoot, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(normalizedRoot + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns the folders to search: all available ones except those the user deselected.
    /// </summary>
    public static IReadOnlyList<string> SelectForSearch(IEnumerable<string> available, IEnumerable<string> excluded)
    {
        ArgumentNullException.ThrowIfNull(available);
        ArgumentNullException.ThrowIfNull(excluded);

        var excludedSet = new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase);
        return [.. available.Where(f => !excludedSet.Contains(f))];
    }
}
