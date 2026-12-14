using System.IO;
using System.Runtime.InteropServices;

namespace InvoiceSearch.Services;

/// <summary>
/// An Outlook folder that can be searched; <see cref="Path"/> is Outlook's <c>FolderPath</c>,
/// e.g. <c>\\name@example.com\Posteingang\Rechnungen</c>.
/// </summary>
public sealed record OutlookFolderInfo(string Path, string EntryId, string StoreId);

/// <summary>
/// An item of an Outlook folder as read from its table, before the item itself is opened.
/// <see cref="MessageId"/> is the Internet message ID, which stays the same when the item is moved; empty if missing.
/// </summary>
public sealed record OutlookItemRow(
    string EntryId, DateTime ReceivedTime, string Subject, string Sender, string MessageClass, string MessageId = "");

/// <summary>
/// A supported attachment of an Outlook item; <see cref="Index"/> is its 1-based position.
/// </summary>
public sealed record OutlookAttachmentInfo(int Index, string FileName);

/// <summary>
/// Thrown if Outlook cannot be used: not installed (only the new Outlook, which has no COM interface),
/// running with another profile, or no longer reachable.
/// </summary>
public sealed class OutlookUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// Reads mail folders, items and attachments of a classic Outlook profile via the Outlook object model.
/// Only reads: nothing is changed, moved or marked as read. Must be used on the thread that opened it.
/// </summary>
public sealed class OutlookSession : IDisposable
{
    // OlDefaultFolders whose folders and subfolders are never searched.
    private static readonly int[] s_excludedDefaultFolders =
    [
        3,  // olFolderDeletedItems
        4,  // olFolderOutbox
        5,  // olFolderSentMail
        16, // olFolderDrafts
        20, // olFolderSyncIssues
        23  // olFolderJunk
    ];

    private const int OlMailItem = 0;
    private const int OlUserItems = 0;
    private const int OlByValue = 1;
    private const int OlExchangePublicFolder = 2;
    private const string PrInternetMessageId = "http://schemas.microsoft.com/mapi/proptag/0x1035001F";

    // Outlook was closed or crashed during the session.
    private static readonly int[] s_disconnectedHResults =
    [
        unchecked((int)0x80010108), // RPC_E_DISCONNECTED
        unchecked((int)0x800706BA), // RPC_S_SERVER_UNAVAILABLE
        unchecked((int)0x800706BE)  // RPC_S_CALL_FAILED
    ];

    private readonly dynamic _application;
    private readonly dynamic _session;
    private readonly Dictionary<string, OutlookFolderInfo> _folders = new(StringComparer.OrdinalIgnoreCase);

    private OutlookSession(dynamic application, dynamic session)
    {
        _application = application;
        _session = session;
    }

    public string ProfileName { get; private init; } = string.Empty;

    /// <summary>
    /// Connects to Outlook with the given profile. A running Outlook is used as it is; if it runs with
    /// another profile, an <see cref="OutlookUnavailableException"/> explains that it must be closed first.
    /// </summary>
    public static OutlookSession Open(string? profileName)
    {
        var type = Type.GetTypeFromProgID("Outlook.Application")
            ?? throw new OutlookUnavailableException(
                "Das klassische Outlook ist nicht installiert. Das neue Outlook bietet keine Schnittstelle für andere Programme.");

        dynamic application;
        try
        {
            application = Activator.CreateInstance(type)!;
        }
        catch (COMException ex)
        {
            throw new OutlookUnavailableException(
                "Outlook konnte nicht gestartet werden. Laufen InvoiceSearch und Outlook mit denselben Rechten (beide ohne „Als Administrator ausführen“)?", ex);
        }

        dynamic session = application.GetNamespace("MAPI");
        try
        {
            if (string.IsNullOrWhiteSpace(profileName))
                session.Logon(Type.Missing, Type.Missing, false, false);
            else
                session.Logon(profileName, Type.Missing, false, false);

            string current = session.CurrentProfileName;
            if (!string.IsNullOrWhiteSpace(profileName) &&
                !string.Equals(current, profileName, StringComparison.OrdinalIgnoreCase))
            {
                throw new OutlookUnavailableException(
                    $"Outlook läuft mit dem Profil „{current}“. Bitte Outlook schließen, damit InvoiceSearch das Profil „{profileName}“ öffnen kann.");
            }

            return new OutlookSession(application, session) { ProfileName = current };
        }
        catch (COMException ex)
        {
            Release(session);
            Release(application);
            throw new OutlookUnavailableException($"Das Outlook-Profil konnte nicht geöffnet werden:\n{ex.Message}", ex);
        }
        catch
        {
            Release(session);
            Release(application);
            throw;
        }
    }

    /// <summary>
    /// Returns all mail folders of all accounts (stores) of the profile, without deleted items, junk,
    /// drafts, outbox, sent items, sync issues and their subfolders, and without public folders.
    /// </summary>
    public IReadOnlyList<OutlookFolderInfo> GetMailFolders()
    {
        _folders.Clear();
        dynamic stores = _session.Stores;
        try
        {
            foreach (dynamic store in stores)
            {
                try
                {
                    if ((int)store.ExchangeStoreType == OlExchangePublicFolder)
                        continue;

                    string storeId = store.StoreID;
                    var excludedRoots = GetExcludedRoots(store);
                    dynamic root = store.GetRootFolder();
                    try
                    {
                        AddMailFolders(root, storeId, excludedRoots);
                    }
                    finally
                    {
                        Release(root);
                    }
                }
                catch (COMException ex) when (!IsDisconnected(ex))
                {
                    // A store that cannot be opened (offline archive, missing PST file) is skipped.
                }
                finally
                {
                    Release(store);
                }
            }
        }
        catch (COMException ex) when (IsDisconnected(ex))
        {
            throw Disconnected(ex);
        }
        finally
        {
            Release(stores);
        }

        return [.. _folders.Values.OrderBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// Returns the mail items with attachments of a folder from <see cref="GetMailFolders"/>.
    /// </summary>
    public IReadOnlyList<OutlookItemRow> GetItemsWithAttachments(string folderPath)
    {
        var folderInfo = GetFolderInfo(folderPath);
        dynamic? folder = null;
        dynamic? table = null;
        dynamic? columns = null;
        try
        {
            folder = _session.GetFolderFromID(folderInfo.EntryId, folderInfo.StoreId);
            table = folder.GetTable("@SQL=\"urn:schemas:httpmail:hasattachment\" = 1", OlUserItems);
            columns = table.Columns;
            columns.RemoveAll();
            foreach (var name in new[] { "EntryID", "ReceivedTime", "Subject", "SenderName", "MessageClass", PrInternetMessageId })
                columns.Add(name);

            var rows = new List<OutlookItemRow>();
            while (!(bool)table.EndOfTable)
            {
                dynamic row = table.GetNextRow();
                try
                {
                    object?[] values = row.GetValues();
                    rows.Add(new OutlookItemRow(
                        values[0] as string ?? string.Empty,
                        values[1] is DateTime received ? received : DateTime.MinValue,
                        values[2] as string ?? string.Empty,
                        values[3] as string ?? string.Empty,
                        values[4] as string ?? string.Empty,
                        values[5] as string ?? string.Empty));
                }
                finally
                {
                    Release(row);
                }
            }

            return rows;
        }
        catch (COMException ex) when (IsDisconnected(ex))
        {
            throw Disconnected(ex);
        }
        finally
        {
            Release(columns);
            Release(table);
            Release(folder);
        }
    }

    /// <summary>
    /// Returns the attachments of an item that are stored in it (no links, no embedded items).
    /// Returns an empty list if the item no longer exists.
    /// </summary>
    public IReadOnlyList<OutlookAttachmentInfo> GetAttachments(string folderPath, string entryId)
    {
        var folderInfo = GetFolderInfo(folderPath);
        dynamic? item = null;
        dynamic? attachments = null;
        try
        {
            item = _session.GetItemFromID(entryId, folderInfo.StoreId);
            attachments = item.Attachments;

            var result = new List<OutlookAttachmentInfo>();
            foreach (dynamic attachment in attachments)
            {
                try
                {
                    if ((int)attachment.Type == OlByValue)
                        result.Add(new OutlookAttachmentInfo((int)attachment.Index, (string)attachment.FileName ?? string.Empty));
                }
                finally
                {
                    Release(attachment);
                }
            }

            return result;
        }
        catch (COMException ex) when (IsDisconnected(ex))
        {
            throw Disconnected(ex);
        }
        catch (COMException)
        {
            // Deleted or moved since the table was read.
            return [];
        }
        finally
        {
            Release(attachments);
            Release(item);
        }
    }

    /// <summary>
    /// Returns the content of an attachment, or <c>null</c> if it cannot be read
    /// (item deleted meanwhile, attachment blocked or broken).
    /// </summary>
    public byte[]? ReadAttachment(string folderPath, string entryId, int index)
    {
        var folderInfo = GetFolderInfo(folderPath);

        // The attachment name comes from the sender and is never used as a path.
        var directory = Path.Combine(Path.GetTempPath(), "InvoiceSearch", "outlook-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(directory, "attachment.bin");

        dynamic? item = null;
        dynamic? attachments = null;
        dynamic? attachment = null;
        try
        {
            Directory.CreateDirectory(directory);
            item = _session.GetItemFromID(entryId, folderInfo.StoreId);
            attachments = item.Attachments;
            attachment = attachments.Item(index);
            attachment.SaveAsFile(file);
            return File.ReadAllBytes(file);
        }
        catch (COMException ex) when (IsDisconnected(ex))
        {
            throw Disconnected(ex);
        }
        catch (Exception ex) when (ex is COMException or IOException)
        {
            return null;
        }
        finally
        {
            Release(attachment);
            Release(attachments);
            Release(item);
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left for the next cleanup of the temp folder.
            }
        }
    }

    public void Dispose()
    {
        Release(_session);
        // Releasing the last reference lets an Outlook started by us exit; a running one stays open.
        Release(_application);
    }

    private OutlookFolderInfo GetFolderInfo(string folderPath)
    {
        if (_folders.Count == 0)
            GetMailFolders();

        return _folders.TryGetValue(folderPath, out var info)
            ? info
            : throw new OutlookUnavailableException($"Der Outlook-Ordner „{folderPath}“ wurde nicht gefunden.");
    }

    private static List<string> GetExcludedRoots(dynamic store)
    {
        var roots = new List<string>();
        foreach (var id in s_excludedDefaultFolders)
        {
            dynamic? folder = null;
            try
            {
                folder = store.GetDefaultFolder(id);
                roots.Add((string)folder.FolderPath);
            }
            catch (COMException ex) when (!IsDisconnected(ex))
            {
                // Data files (PST) do not have every default folder.
            }
            finally
            {
                Release(folder);
            }
        }

        return roots;
    }

    private void AddMailFolders(dynamic parent, string storeId, List<string> excludedRoots)
    {
        dynamic children = parent.Folders;
        try
        {
            foreach (dynamic folder in children)
            {
                try
                {
                    string path = folder.FolderPath;
                    if (excludedRoots.Any(root => OutlookFolders.IsInSubtree(path, root)))
                        continue;

                    if ((int)folder.DefaultItemType == OlMailItem)
                        _folders[path] = new OutlookFolderInfo(path, (string)folder.EntryID, storeId);

                    AddMailFolders(folder, storeId, excludedRoots);
                }
                finally
                {
                    Release(folder);
                }
            }
        }
        finally
        {
            Release(children);
        }
    }

    private static bool IsDisconnected(COMException ex) => s_disconnectedHResults.Contains(ex.HResult);

    private static OutlookUnavailableException Disconnected(COMException ex) =>
        new("Die Verbindung zu Outlook ist abgebrochen. Wurde Outlook beendet?", ex);

    private static void Release(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
            Marshal.ReleaseComObject(comObject);
    }
}
