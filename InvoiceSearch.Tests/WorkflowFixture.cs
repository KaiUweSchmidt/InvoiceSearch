using System.IO;
using System.Runtime.CompilerServices;
using InvoiceSearch.Data;
using InvoiceSearch.Models;
using InvoiceSearch.Services;
using Microsoft.Data.Sqlite;

namespace InvoiceSearch.Tests;

/// <summary>
/// In-memory database, a temporary folder and fakes for mail access and classifier.
/// </summary>
public abstract class WorkflowFixture : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    protected WorkflowFixture()
    {
        _connection.Open();
        Accounts = new AccountRepository(_connection);
        Cache = new DocumentCacheRepository(_connection);
        Rules = new ClassificationRuleRepository(_connection);
    }

    /// <summary>For setting up states older versions left behind.</summary>
    protected SqliteConnection Connection => _connection;

    protected AccountRepository Accounts { get; }

    protected DocumentCacheRepository Cache { get; }

    protected ClassificationRuleRepository Rules { get; }

    protected string TempDirectory { get; } =
        Path.Combine(Path.GetTempPath(), "InvoiceSearchTests", Guid.NewGuid().ToString("N"));

    protected EmailAccount AddAccount(string name = "Test")
    {
        Accounts.Add(new EmailAccount { DisplayName = name, EncryptedPassword = [1] });
        return Accounts.GetAll().Single(a => a.DisplayName == name);
    }

    /// <summary>
    /// A document whose content differs per UID unless <paramref name="data"/> is given, so that only
    /// documents meant as copies of the same content are duplicates.
    /// </summary>
    protected static CachedDocument Document(
        int accountId, uint uid, bool isInvoice = true, string name = "rechnung.pdf", byte[]? data = null) => new()
    {
        AccountId = accountId,
        Uid = uid,
        AttachmentName = name,
        DocumentText = "Rechnung",
        AttachmentData = data ?? [1, 2, 3, (byte)uid],
        ReceivedDate = new DateTime(2026, 1, 20),
        InvoiceDate = "2026-01-15",
        IsInvoice = isInvoice
    };

    public void Dispose()
    {
        Rules.Dispose();
        Cache.Dispose();
        Accounts.Dispose();
        _connection.Dispose();
        if (Directory.Exists(TempDirectory))
            Directory.Delete(TempDirectory, recursive: true);
        GC.SuppressFinalize(this);
    }

    protected sealed class FakeClassifier(Func<InvoiceAnalysis?> analyze) : IInvoiceClassifier
    {
        public Task<InvoiceAnalysis?> AnalyzeDocumentAsync(
            ClassificationInput input, IReadOnlyList<ClassificationRule>? customRules, CancellationToken cancellationToken)
            => Task.FromResult(analyze());
    }

    protected sealed class FakeSession(IReadOnlyList<string> folders, Func<IMailFolderSearch> create) : IMailAccountSession
    {
        public bool IsDisposed { get; private set; }

        public IReadOnlyList<string> Folders => folders;

        public IMailFolderSearch CreateFolderSearch() => create();

        public void Dispose() => IsDisposed = true;
    }

    protected sealed class FakeSearch(params CachedDocument[] documents) : IMailFolderSearch
    {
        public uint? LastProcessedUid { get; init; }

        public int UncheckedAttachments { get; init; }

        public int PdfsWithoutText { get; init; }

        public uint? UidValidity { get; init; }

        public bool UidValidityChanged { get; init; }

        public IReadOnlyList<OutlookRelocation> Relocations { get; init; } = [];

        /// <summary>Thrown after all documents were returned.</summary>
        public Exception? Failure { get; init; }

        public async IAsyncEnumerable<CachedDocument> SearchAccountAsync(
            EmailAccount account,
            string folderName,
            IInvoiceClassifier classifier,
            IReadOnlyList<ClassificationRule>? classificationRules = null,
            uint? startAfterUid = null,
            uint? expectedUidValidity = null,
            IProgress<string>? progress = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default,
            ManualDecisionIndex? manualDecisions = null)
        {
            await Task.CompletedTask;
            foreach (var document in documents)
                yield return document with { Folder = folderName };
            if (Failure is not null)
                throw Failure;
        }
    }
}
