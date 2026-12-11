using System.IO;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class AttachmentFileServiceTests : IDisposable
{
    private static readonly byte[] s_data = [1, 2, 3];

    private readonly string _root;
    private readonly string _targetDir;

    public AttachmentFileServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"attachment-test-{Guid.NewGuid():N}");
        _targetDir = Path.Combine(_root, "target");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Theory]
    [InlineData(@"..\x.pdf", "x.pdf")]
    [InlineData("../x.pdf", "x.pdf")]
    [InlineData(@"..\..\..\x.pdf", "x.pdf")]
    [InlineData(@"C:\x.pdf", "x.pdf")]
    [InlineData("C:x.pdf", "C_x.pdf")]
    [InlineData(@"\\server\share\x.pdf", "x.pdf")]
    [InlineData("/etc/x.pdf", "x.pdf")]
    [InlineData("a<b>c:d\"e|f?g*h.pdf", "a_b_c_d_e_f_g_h.pdf")]
    [InlineData("x.pdf:stream", "x.pdf_stream")]
    [InlineData("tab\there.pdf", "tab_here.pdf")]
    [InlineData("rechnung\u202Efdp.exe", "rechnung_fdp.exe")]
    [InlineData("  .x.pdf. . ", "x.pdf")]
    [InlineData("Rechnung März 2026.pdf", "Rechnung März 2026.pdf")]
    public void WhenNameContainsPathOrInvalidCharsThenSanitizeReturnsPlainFileName(string input, string expected)
    {
        Assert.Equal(expected, AttachmentFileService.SanitizeFileName(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("..")]
    [InlineData(@"..\")]
    [InlineData("dir/")]
    [InlineData(". . .")]
    [InlineData("???")]
    public void WhenNameIsEmptyAfterSanitizingThenFallbackNameIsUsed(string? input)
    {
        Assert.Equal(AttachmentFileService.FallbackFileName, AttachmentFileService.SanitizeFileName(input));
    }

    [Theory]
    [InlineData("CON.pdf", "_CON.pdf")]
    [InlineData("con.pdf", "_con.pdf")]
    [InlineData("NUL", "_NUL")]
    [InlineData("aux.tar.gz", "_aux.tar.gz")]
    [InlineData("COM1.txt", "_COM1.txt")]
    [InlineData("LPT9.pdf", "_LPT9.pdf")]
    [InlineData("CON .pdf", "_CON .pdf")]
    [InlineData("CONTRACT.pdf", "CONTRACT.pdf")]
    [InlineData("COM10.pdf", "COM10.pdf")]
    public void WhenNameIsReservedWindowsNameThenItIsPrefixed(string input, string expected)
    {
        Assert.Equal(expected, AttachmentFileService.SanitizeFileName(input));
    }

    [Fact]
    public void WhenNameIsTooLongThenItIsShortenedAndKeepsExtension()
    {
        var name = new string('a', 300) + ".pdf";

        var result = AttachmentFileService.SanitizeFileName(name);

        Assert.Equal(120, result.Length);
        Assert.EndsWith("a.pdf", result);
    }

    [Fact]
    public void WhenNameIsShortenedThenNoSurrogatePairIsSplit()
    {
        var name = new string('a', 115) + "\U0001F600\U0001F600" + ".pdf";

        var result = AttachmentFileService.SanitizeFileName(name);

        Assert.True(result.Length <= 120);
        Assert.False(char.IsHighSurrogate(result[^5]));
        Assert.EndsWith(".pdf", result);
    }

    [Theory]
    [InlineData(@"..\x.pdf")]
    [InlineData(@"..\..\x.pdf")]
    [InlineData("../x.pdf")]
    [InlineData(@"C:\x.pdf")]
    [InlineData(@"\\server\share\x.pdf")]
    [InlineData("a<b>:c?.pdf")]
    [InlineData("CON.pdf")]
    [InlineData("")]
    public void WhenWritingUntrustedNameThenFileLandsDirectlyInTargetDirectory(string name)
    {
        var path = AttachmentFileService.WriteToDirectory(_targetDir, name, s_data);

        Assert.Equal(Path.GetFullPath(_targetDir), Path.GetDirectoryName(path));
        Assert.Equal(s_data, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void WhenFileAlreadyExistsThenUniqueNamesAreUsed()
    {
        var first = AttachmentFileService.WriteToDirectory(_targetDir, "x.pdf", new byte[] { 1 });
        var second = AttachmentFileService.WriteToDirectory(_targetDir, "x.pdf", new byte[] { 2 });
        var third = AttachmentFileService.WriteToDirectory(_targetDir, @"..\x.pdf", new byte[] { 3 });

        Assert.Equal("x.pdf", Path.GetFileName(first));
        Assert.Equal("x (1).pdf", Path.GetFileName(second));
        Assert.Equal("x (2).pdf", Path.GetFileName(third));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(first));
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(second));
        Assert.Equal(new byte[] { 3 }, File.ReadAllBytes(third));
    }

    [Theory]
    [InlineData("2026-01-15", @"2026\01 Januar")]
    [InlineData("2025-03-01", @"2025\03 März")]
    [InlineData("2026-12-31", @"2026\12 Dezember")]
    public void WhenInvoiceDateIsValidThenSubdirectoryIsYearAndMonth(string date, string expected)
    {
        Assert.Equal(expected, AttachmentFileService.GetExportSubdirectory(date));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("kein Datum")]
    public void WhenInvoiceDateIsMissingOrInvalidThenSubdirectoryIsUnknown(string? date)
    {
        Assert.Equal("Unbekannt", AttachmentFileService.GetExportSubdirectory(date));
    }

    [Fact]
    public void WhenSameMonthOfDifferentYearsIsExportedThenFoldersAreSeparate()
    {
        var path2025 = AttachmentFileService.Export(_targetDir, "2025-01-10", "r.pdf", s_data);
        var path2026 = AttachmentFileService.Export(_targetDir, "2026-01-10", "r.pdf", s_data);

        Assert.Equal(Path.Combine(_targetDir, "2025", "01 Januar", "r.pdf"), path2025);
        Assert.Equal(Path.Combine(_targetDir, "2026", "01 Januar", "r.pdf"), path2026);
    }

    [Fact]
    public void WhenExportedWithoutDateThenFileLandsInUnknownFolder()
    {
        var path = AttachmentFileService.Export(_targetDir, null, "r.pdf", s_data);

        Assert.Equal(Path.Combine(_targetDir, "Unbekannt", "r.pdf"), path);
    }

    [Fact]
    public void WhenExportingTraversalNameThenFileStaysInMonthFolder()
    {
        var path = AttachmentFileService.Export(_targetDir, "2026-01-10", @"..\..\..\x.pdf", s_data);

        Assert.Equal(Path.Combine(_targetDir, "2026", "01 Januar", "x.pdf"), path);
    }

    [Theory]
    [InlineData("x.pdf", true)]
    [InlineData("X.PDF", true)]
    [InlineData("x.txt", true)]
    [InlineData("X.TXT", true)]
    [InlineData("x.csv", false)]
    [InlineData("x.html", false)]
    [InlineData("x.htm", false)]
    [InlineData("x.xml", false)]
    [InlineData("x.exe", false)]
    [InlineData("x.pdf.exe", false)]
    [InlineData("x.lnk", false)]
    [InlineData("x.pdf.", true)]
    [InlineData("rechnung\u202Efdp.exe", false)]
    [InlineData("x", false)]
    [InlineData(null, false)]
    public void WhenCheckingExtensionThenOnlyKnownTypesAreOpenable(string? name, bool expected)
    {
        Assert.Equal(expected, AttachmentFileService.IsOpenable(name));
    }

    [Fact]
    public void WhenWritingForOpeningThenEachFileGetsItsOwnSubfolder()
    {
        var first = AttachmentFileService.WriteForOpening(_root, @"..\x.pdf", s_data);
        var second = AttachmentFileService.WriteForOpening(_root, "x.pdf", s_data);

        Assert.NotEqual(Path.GetDirectoryName(first), Path.GetDirectoryName(second));
        Assert.Equal(Path.GetFullPath(_root), Path.GetDirectoryName(Path.GetDirectoryName(first)));
        Assert.Equal("x.pdf", Path.GetFileName(first));
        Assert.Equal("x.pdf", Path.GetFileName(second));
    }

    [Fact]
    public void WhenOpenFoldersAreOlderThanLimitThenTheyAreDeleted()
    {
        var oldDir = CreateOpenFolder(DateTime.UtcNow.AddDays(-2));
        var newDir = CreateOpenFolder(DateTime.UtcNow.AddHours(-1));

        AttachmentFileService.DeleteOldOpenFolders(_root, DateTime.UtcNow.AddDays(-1));

        Assert.False(Directory.Exists(oldDir));
        Assert.True(Directory.Exists(newDir));
    }

    [Fact]
    public void WhenOldFolderIsNotAGuidThenItIsKept()
    {
        var foreignDir = Path.Combine(_root, "foreign");
        Directory.CreateDirectory(foreignDir);
        Directory.SetLastWriteTimeUtc(foreignDir, DateTime.UtcNow.AddDays(-5));

        AttachmentFileService.DeleteOldOpenFolders(_root, DateTime.UtcNow.AddDays(-1));

        Assert.True(Directory.Exists(foreignDir));
    }

    [Fact]
    public void WhenOldFolderContainsOpenFileThenCleanupDoesNotThrow()
    {
        var lockedDir = CreateOpenFolder(DateTime.UtcNow.AddDays(-2));
        var deletableDir = CreateOpenFolder(DateTime.UtcNow.AddDays(-2));

        using (new FileStream(Path.Combine(lockedDir, "x.pdf"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            AttachmentFileService.DeleteOldOpenFolders(_root, DateTime.UtcNow.AddDays(-1));
        }

        Assert.True(Directory.Exists(lockedDir));
        Assert.False(Directory.Exists(deletableDir));
    }

    [Fact]
    public void WhenTempRootDoesNotExistThenCleanupDoesNothing()
    {
        AttachmentFileService.DeleteOldOpenFolders(Path.Combine(_root, "missing"), DateTime.UtcNow);
    }

    [Fact]
    public void WhenWritingForOpeningThenOldOpenFoldersAreRemoved()
    {
        var oldDir = CreateOpenFolder(DateTime.UtcNow.AddDays(-2));

        var path = AttachmentFileService.WriteForOpening(_root, "x.pdf", s_data);

        Assert.False(Directory.Exists(oldDir));
        Assert.True(File.Exists(path));
    }

    private string CreateOpenFolder(DateTime lastWriteUtc)
    {
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "x.pdf"), s_data);
        Directory.SetLastWriteTimeUtc(dir, lastWriteUtc);
        return dir;
    }
}
