using System.IO.Compression;

namespace MultiExplorer.Tests;

public sealed class ArchiveCatalogTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.ArchiveTests.").FullName;
    private string ZipPath => Path.Combine(_root, "sample.zip");
    private string Destination => Path.Combine(_root, "output");

    private void CreateZip(params (string Name, string Content)[] entries)
    {
        using var zip = ZipFile.Open(ZipPath, ZipArchiveMode.Create);
        foreach ((string name, string content) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(content);
        }
    }

    [Theory]
    [InlineData("7Zip.LZMA2.7z")]
    [InlineData("Rar.rar")]
    [InlineData("Rar.solid.rar")]
    [InlineData("Rar5.rar")]
    [InlineData("Rar5.solid.rar")]
    public async Task AdditionalFormats_BrowseAndExtractAllAndSelectedFiles(string name)
    {
        string archivePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Archives", name);
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(archivePath, CancellationToken.None);
        Assert.NotEmpty(catalog.GetChildren(""));
        ArchiveExtractionResult result = await catalog.ExtractAsync(Destination, "", null, false, null, CancellationToken.None);
        Assert.True(result.Extracted > 0);
        string[] extracted = Directory.GetFiles(Destination, "*", SearchOption.AllDirectories);
        Assert.Equal(result.Extracted, extracted.Length);
        // Verify selected extraction matches the complete archive's actual bytes,
        // including solid archives which must decode preceding unselected entries.
        string chosen = extracted.Order(StringComparer.OrdinalIgnoreCase).Last();
        string relative = Path.GetRelativePath(Destination, chosen).Replace('\\', '/');
        string selectedDestination = Path.Combine(_root, "selected");
        result = await catalog.ExtractAsync(selectedDestination, "", [relative], false, null, CancellationToken.None);
        Assert.Equal(1, result.Extracted);
        string selected = Assert.Single(Directory.GetFiles(selectedDestination, "*", SearchOption.AllDirectories));
        Assert.Equal(await File.ReadAllBytesAsync(chosen), await File.ReadAllBytesAsync(selected));
    }

    [Theory]
    [InlineData("test.zip")]
    [InlineData("TEST.7Z")]
    [InlineData("test.Rar")]
    [InlineData("test.tar")]
    [InlineData("TEST.TAR")]
    [InlineData("TEST.TAR.GZ")]
    [InlineData("test.tar.bz2")]
    [InlineData("test.tar.xz")]
    [InlineData("test.tar.zst")]
    [InlineData("test.tar.zstd")]
    [InlineData("test.tgz")]
    [InlineData("test.tbz")]
    [InlineData("test.tbz2")]
    [InlineData("test.txz")]
    [InlineData("test.tzst")]
    [InlineData("test.tzstd")]
    public void RecognizesSupportedFormats(string name) => Assert.True(ArchiveCatalog.IsSupported(name));

    [Fact]
    public async Task Browse_IncludesImplicitFoldersEmptyFoldersAndUnicode()
    {
        CreateZip(("hello.txt", "hello"), ("nested/deeper/文書.txt", "contents"), ("empty/", ""));
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ZipPath, CancellationToken.None);
        Assert.Equal(["empty", "nested", "hello.txt"], catalog.GetChildren("").Select(item => item.Name));
        Assert.Equal("文書.txt", Assert.Single(catalog.GetChildren("nested/deeper")).Name);
        Assert.Empty(catalog.GetChildren("empty"));
        // Browsing must release its handle, so normal rename/move still works outside the archive.
        File.Move(ZipPath, ZipPath + ".moved");
    }

    [Fact]
    public async Task ExtractSelection_IncludesDescendantsAndUsesCurrentFolderAsRoot()
    {
        CreateZip(("folder/child/one.txt", "one"), ("folder/child/empty/", ""),
            ("folder/skip.txt", "skip"), ("root.txt", "root"));
        byte[] original = await File.ReadAllBytesAsync(ZipPath);
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ZipPath, CancellationToken.None);
        ArchiveExtractionResult result = await catalog.ExtractAsync(Destination, "folder",
            ["folder/child", "folder/child/one.txt"], false, null, CancellationToken.None);
        Assert.Equal(1, result.Extracted);
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(Destination, "child", "one.txt")));
        Assert.True(Directory.Exists(Path.Combine(Destination, "child", "empty")));
        Assert.False(File.Exists(Path.Combine(Destination, "skip.txt")));
        Assert.Equal(original, await File.ReadAllBytesAsync(ZipPath));
    }

    [Fact]
    public async Task ExtractAll_SkipsExistingUnlessOverwriteExplicitlyChosen()
    {
        CreateZip(("one.txt", "new"), ("empty/", ""));
        Directory.CreateDirectory(Destination);
        string target = Path.Combine(Destination, "one.txt");
        await File.WriteAllTextAsync(target, "existing");
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ZipPath, CancellationToken.None);
        ArchiveExtractionResult result = await catalog.ExtractAsync(Destination, "", null, false, null, CancellationToken.None);
        Assert.Equal(new ArchiveExtractionResult(0, 1), result);
        Assert.Equal("existing", await File.ReadAllTextAsync(target));
        Assert.True(Directory.Exists(Path.Combine(Destination, "empty")));
        result = await catalog.ExtractAsync(Destination, "", null, true, null, CancellationToken.None);
        Assert.Equal(new ArchiveExtractionResult(1, 0), result);
        Assert.Equal("new", await File.ReadAllTextAsync(target));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("folder/../../outside.txt")]
    [InlineData("C:/outside.txt")]
    [InlineData("/outside.txt")]
    [InlineData("\\\\server\\share\\outside.txt")]
    [InlineData("name.txt:stream")]
    [InlineData("name. /test.txt")]
    [InlineData("folder//file")]
    [InlineData("NUL.txt")]
    [InlineData("com1/file")]
    [InlineData("COM¹.txt")]
    public async Task RejectsUnsafeArchivePaths(string name)
    {
        CreateZip((name, "data"));
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveCatalog.LoadAsync(ZipPath, CancellationToken.None));
        Assert.False(Directory.Exists(Destination));
    }

    [Theory]
    [InlineData("same.txt", "SAME.TXT")]
    [InlineData("folder", "folder/file.txt")]
    [InlineData("folder/file.txt", "folder")]
    public async Task RejectsWindowsNameCollisions(string first, string second)
    {
        CreateZip((first, "one"), (second, "two"));
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveCatalog.LoadAsync(ZipPath, CancellationToken.None));
    }

    [Fact]
    public async Task RejectsArchiveSymlinks()
    {
        using (var zip = ZipFile.Open(ZipPath, ZipArchiveMode.Create))
            zip.CreateEntry("link").ExternalAttributes = unchecked((int)0xA1FF0000);
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveCatalog.LoadAsync(ZipPath, CancellationToken.None));
    }

    [Fact]
    public async Task RejectsChangedArchiveBeforeWritingAnything()
    {
        CreateZip(("one.txt", "one"));
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ZipPath, CancellationToken.None);
        using (var zip = ZipFile.Open(ZipPath, ZipArchiveMode.Update)) zip.CreateEntry("two.txt");
        await Assert.ThrowsAsync<IOException>(() => catalog.ExtractAsync(Destination, "", null, false, null, CancellationToken.None));
        Assert.False(Directory.Exists(Destination));
    }

    [Fact]
    public async Task CancellationKeepsCompletedFilesAndStopsBeforeNextFile()
    {
        CreateZip(("one.txt", "one"), ("two.txt", "two"));
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ZipPath, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress(_ => cancellation.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.ExtractAsync(Destination, "", null,
            false, progress, cancellation.Token));
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(Destination, "one.txt")));
        Assert.False(File.Exists(Path.Combine(Destination, "two.txt")));
        Assert.Empty(Directory.GetFiles(Destination, "*.tmp"));
    }

    [Fact]
    public async Task FailedReplacementKeepsExistingDestinationAndRemovesTemporaryFile()
    {
        CreateZip(("one.txt", "new"));
        Directory.CreateDirectory(Destination);
        string target = Path.Combine(Destination, "one.txt");
        await File.WriteAllTextAsync(target, "existing");
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ZipPath, CancellationToken.None);
        using (File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Exception? error = await Record.ExceptionAsync(() => catalog.ExtractAsync(Destination, "", null, true, null, CancellationToken.None));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        }
        Assert.Equal("existing", await File.ReadAllTextAsync(target));
        Assert.Empty(Directory.GetFiles(Destination, "*.tmp"));
    }

    [Fact]
    public async Task RejectsExistingDestinationLinkWithoutWritingOutsideDestination()
    {
        CreateZip(("linked/one.txt", "new"));
        Directory.CreateDirectory(Destination);
        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        string link = Path.Combine(Destination, "linked");
        Directory.CreateSymbolicLink(link, outside);
        try
        {
            ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ZipPath, CancellationToken.None);
            await Assert.ThrowsAsync<IOException>(() => catalog.ExtractAsync(Destination, "", null, true, null, CancellationToken.None));
            Assert.Empty(Directory.GetFileSystemEntries(outside));
        }
        finally { Directory.Delete(link); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ReplacedArchiveWithPreservedMetadata_IsRejectedBeforeWriting(bool reorder, bool overwrite)
    {
        CreateZip(("a.txt", "111"), ("b.txt", "222"));
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ZipPath, CancellationToken.None);
        long length = new FileInfo(ZipPath).Length;
        DateTime timestamp = File.GetLastWriteTimeUtc(ZipPath);
        File.Delete(ZipPath);
        if (reorder) CreateZip(("b.txt", "222"), ("a.txt", "111"));
        else CreateZip(("z.txt", "111"), ("b.txt", "222"));
        File.SetLastWriteTimeUtc(ZipPath, timestamp);
        Assert.Equal(length, new FileInfo(ZipPath).Length);
        Directory.CreateDirectory(Destination);
        string existing = Path.Combine(Destination, "a.txt");
        await File.WriteAllTextAsync(existing, "keep existing");

        IOException error = await Assert.ThrowsAsync<IOException>(() => catalog.ExtractAsync(
            Destination, "", ["a.txt"], overwrite, null, CancellationToken.None));

        Assert.Contains("archive has changed", error.Message);
        Assert.Equal("keep existing", await File.ReadAllTextAsync(existing));
        Assert.Single(Directory.GetFiles(Destination));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
    private sealed class InlineProgress(Action<ArchiveExtractionProgress> report) : IProgress<ArchiveExtractionProgress>
    {
        public void Report(ArchiveExtractionProgress value) => report(value);
    }
}
