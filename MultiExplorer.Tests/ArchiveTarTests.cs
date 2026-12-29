using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace MultiExplorer.Tests;

public sealed class ArchiveTarTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.TarTests.").FullName;
    private string ArchivePath => Path.Combine(_root, "sample.tar");
    private string Destination => Path.Combine(_root, "output");

    [Theory]
    [InlineData(".tar.gz")]
    [InlineData(".TGZ")]
    public async Task CompressedTarSupportsSelectedExtractionOverwriteCancellationAndChangeDetection(string extension)
    {
        await CreateTarAsync(TarEntryFormat.Pax, ("./folder/one.txt", "one"),
            ("./folder/two.txt", "two"), ("./folder/empty/", null), ("./root.txt", "root"));
        string path = await GzipTarAsync(extension);
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(path, CancellationToken.None);
        Assert.Equal(["folder", "root.txt"], catalog.GetChildren("").Select(item => item.Name));
        Directory.CreateDirectory(Destination);
        await File.WriteAllTextAsync(Path.Combine(Destination, "one.txt"), "existing");
        ArchiveExtractionResult result = await catalog.ExtractAsync(Destination, "folder",
            ["folder/one.txt"], false, null, CancellationToken.None);
        Assert.Equal(new ArchiveExtractionResult(0, 1), result);
        Assert.Equal("existing", await File.ReadAllTextAsync(Path.Combine(Destination, "one.txt")));
        result = await catalog.ExtractAsync(Destination, "folder", ["folder/one.txt"], true, null, CancellationToken.None);
        Assert.Equal(new ArchiveExtractionResult(1, 0), result);
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(Destination, "one.txt")));
        using var cancelled = new CancellationTokenSource();
        var progress = new InlineProgress(_ => cancelled.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.ExtractAsync(
            Path.Combine(_root, "cancelled"), "folder", ["folder/one.txt", "folder/two.txt"],
            false, progress, cancelled.Token));
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(_root, "cancelled", "one.txt")));
        Assert.False(File.Exists(Path.Combine(_root, "cancelled", "two.txt")));
        Assert.Empty(Directory.GetFiles(_root, "*.tmp", SearchOption.AllDirectories));
        await File.AppendAllTextAsync(path, "changed");
        await Assert.ThrowsAsync<IOException>(() => catalog.ExtractAsync(Destination, "", null, true, null, CancellationToken.None));
        File.Move(path, path + ".moved"); // Indexing and extraction leave no open decoder/file handles.
    }

    [Fact]
    public async Task CompressedTarValidatesPathsAndTheCompressionTrailer()
    {
        await CreateTarAsync(TarEntryFormat.Pax, ("./../outside.txt", "unsafe"));
        string unsafePath = await GzipTarAsync(".tgz");
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveCatalog.LoadAsync(unsafePath, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(_root, "outside.txt")));
        await CreateTarAsync(TarEntryFormat.Pax, ("./safe.txt", "safe"));
        string damaged = await GzipTarAsync(".tar.gz");
        byte[] bytes = await File.ReadAllBytesAsync(damaged);
        bytes[^8] ^= 0x80; // CRC32 in the Gzip trailer, after the TAR end markers.
        await File.WriteAllBytesAsync(damaged, bytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveCatalog.LoadAsync(damaged, CancellationToken.None));
    }

    private async Task<string> GzipTarAsync(string extension)
    {
        string path = Path.Combine(_root, "compressed" + extension);
        await using var source = File.OpenRead(ArchivePath);
        await using var output = File.Create(path);
        await using var gzip = new GZipStream(output, CompressionLevel.Fastest);
        await source.CopyToAsync(gzip);
        return path;
    }

    [Theory]
    [InlineData(TarEntryFormat.V7)]
    [InlineData(TarEntryFormat.Ustar)]
    [InlineData(TarEntryFormat.Pax)]
    [InlineData(TarEntryFormat.Gnu)]
    public async Task BrowseAndExtract_PreservesFilesAfterRootEntries(TarEntryFormat format)
    {
        await CreateTarAsync(format, ("./", null), ("./folder/empty/", null),
            ("./folder/one.txt", "first file"), ("././root.txt", "second file"));
        byte[] original = await File.ReadAllBytesAsync(ArchivePath);
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ArchivePath, CancellationToken.None);
        Assert.Equal(["folder", "root.txt"], catalog.GetChildren("").Select(item => item.Name));
        Assert.Equal(["empty", "one.txt"], catalog.GetChildren("folder").Select(item => item.Name));
        Assert.Empty(catalog.GetChildren("folder/empty"));
        ArchiveExtractionResult result = await catalog.ExtractAsync(Destination, "", null,
            false, null, CancellationToken.None);
        Assert.Equal(new ArchiveExtractionResult(2, 0), result);
        Assert.Equal("first file", await File.ReadAllTextAsync(Path.Combine(Destination, "folder", "one.txt")));
        Assert.Equal("second file", await File.ReadAllTextAsync(Path.Combine(Destination, "root.txt")));
        Assert.True(Directory.Exists(Path.Combine(Destination, "folder", "empty")));
        Assert.Equal(original, await File.ReadAllBytesAsync(ArchivePath));
        File.Move(ArchivePath, ArchivePath + ".moved"); // No archive handle remains open.
    }

    [Fact]
    public async Task ExtractSelected_UsesCurrentFolderAndHonorsOverwrite()
    {
        await CreateTarAsync(TarEntryFormat.Pax, (".", null), ("./folder/child/one.txt", "new"),
            ("./folder/child/empty/", null), ("./folder/skip.txt", "skip"), ("./root.txt", "root"));
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ArchivePath, CancellationToken.None);
        Directory.CreateDirectory(Path.Combine(Destination, "child"));
        string target = Path.Combine(Destination, "child", "one.txt");
        await File.WriteAllTextAsync(target, "existing");
        ArchiveExtractionResult result = await catalog.ExtractAsync(Destination, "folder",
            ["folder/child", "folder/child/one.txt"], false, null, CancellationToken.None);
        Assert.Equal(new ArchiveExtractionResult(0, 1), result);
        Assert.Equal("existing", await File.ReadAllTextAsync(target));
        result = await catalog.ExtractAsync(Destination, "folder", ["folder/child"],
            true, null, CancellationToken.None);
        Assert.Equal(new ArchiveExtractionResult(1, 0), result);
        Assert.Equal("new", await File.ReadAllTextAsync(target));
        Assert.Single(Directory.GetFiles(Destination, "*", SearchOption.AllDirectories));
        Assert.True(Directory.Exists(Path.Combine(Destination, "child", "empty")));
    }

    [Theory]
    [InlineData(TarEntryFormat.Pax)]
    [InlineData(TarEntryFormat.Gnu)]
    public async Task LongUnicodeNames_ExtractCorrectContent(TarEntryFormat format)
    {
        string name = "folder/" + new string('a', 110) + "-文書.txt";
        await CreateTarAsync(format, ("./" + name, "Unicode contents"));
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ArchivePath, CancellationToken.None);
        Assert.Equal(name, Assert.Single(catalog.GetChildren("folder")).Path);
        await catalog.ExtractAsync(Destination, "", [name], false, null, CancellationToken.None);
        Assert.Equal("Unicode contents", await File.ReadAllTextAsync(Path.Combine(Destination, name)));
    }

    [Theory]
    [InlineData("./../outside.txt")]
    [InlineData("./folder/../../outside.txt")]
    [InlineData("/outside.txt")]
    [InlineData("./C:/outside.txt")]
    [InlineData("./NUL.txt")]
    public async Task RejectsUnsafePathsAfterRemovingRootPrefix(string name)
    {
        await CreateTarAsync(TarEntryFormat.Pax, (name, "unsafe"));
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveCatalog.LoadAsync(ArchivePath, CancellationToken.None));
        Assert.False(Directory.Exists(Destination));
    }

    [Fact]
    public async Task RejectsNamesThatCollideAfterRemovingRootPrefix()
    {
        await CreateTarAsync(TarEntryFormat.Pax, ("one.txt", "one"), ("./ONE.txt", "two"));
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveCatalog.LoadAsync(ArchivePath, CancellationToken.None));
    }

    [Theory]
    [InlineData(TarEntryType.SymbolicLink)]
    [InlineData(TarEntryType.HardLink)]
    public async Task RejectsArchiveLinks(TarEntryType type)
    {
        await using (var stream = File.Create(ArchivePath))
        await using (var writer = new TarWriter(stream, TarEntryFormat.Pax))
            await writer.WriteEntryAsync(new PaxTarEntry(type, "./link") { LinkName = "../outside.txt" });
        await Assert.ThrowsAsync<InvalidDataException>(() => ArchiveCatalog.LoadAsync(ArchivePath, CancellationToken.None));
    }

    [Fact]
    public async Task EmptyArchive_OpensWithoutFiles()
    {
        await File.WriteAllBytesAsync(ArchivePath, new byte[1024]);
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ArchivePath, CancellationToken.None);
        Assert.Empty(catalog.GetChildren(""));
        Assert.Equal(new ArchiveExtractionResult(0, 0), await catalog.ExtractAsync(Destination,
            "", null, false, null, CancellationToken.None));
    }

    [Fact]
    public async Task CancellationKeepsCompletedFilesAndRemovesTemporaryOutput()
    {
        await CreateTarAsync(TarEntryFormat.Pax, ("one.txt", "one"), ("two.txt", "two"));
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ArchivePath, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress(_ => cancellation.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.ExtractAsync(Destination,
            "", null, false, progress, cancellation.Token));
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(Destination, "one.txt")));
        Assert.False(File.Exists(Path.Combine(Destination, "two.txt")));
        Assert.Empty(Directory.GetFiles(Destination, "*.tmp"));
    }

    [Fact]
    public async Task TruncatedArchive_DoesNotReplaceExistingFile()
    {
        await CreateTarAsync(TarEntryFormat.Ustar, ("one.txt", new string('a', 4096)));
        byte[] complete = await File.ReadAllBytesAsync(ArchivePath);
        await File.WriteAllBytesAsync(ArchivePath, complete[..514]); // Header and only two data bytes.
        Directory.CreateDirectory(Destination);
        string target = Path.Combine(Destination, "one.txt");
        await File.WriteAllTextAsync(target, "existing");
        await Assert.ThrowsAnyAsync<IOException>(async () =>
        {
            ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(ArchivePath, CancellationToken.None);
            await catalog.ExtractAsync(Destination, "", null, true, null, CancellationToken.None);
        });
        Assert.Equal("existing", await File.ReadAllTextAsync(target));
        Assert.Empty(Directory.GetFiles(Destination, "*.tmp"));
    }

    [Fact]
    public async Task SpecialUnixEntries_AreNotExposedAsRegularFiles()
    {
        await using (var stream = File.Create(ArchivePath))
        await using (var writer = new TarWriter(stream, TarEntryFormat.Pax))
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.Fifo, "pipe"));
        await Assert.ThrowsAsync<NotSupportedException>(() => ArchiveCatalog.LoadAsync(ArchivePath, CancellationToken.None));
    }

    private async Task CreateTarAsync(TarEntryFormat format, params (string Name, string? Content)[] entries)
    {
        await using var stream = File.Create(ArchivePath);
        await using var writer = new TarWriter(stream, format);
        foreach ((string name, string? content) in entries)
        {
            TarEntryType type = content is null ? TarEntryType.Directory
                : format == TarEntryFormat.V7 ? TarEntryType.V7RegularFile : TarEntryType.RegularFile;
            TarEntry entry = format switch
            {
                TarEntryFormat.V7 => new V7TarEntry(type, name),
                TarEntryFormat.Ustar => new UstarTarEntry(type, name),
                TarEntryFormat.Gnu => new GnuTarEntry(type, name),
                _ => new PaxTarEntry(type, name),
            };
            using var data = new MemoryStream(Encoding.UTF8.GetBytes(content ?? ""));
            if (content is not null) entry.DataStream = data;
            await writer.WriteEntryAsync(entry);
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class InlineProgress(Action<ArchiveExtractionProgress> report) : IProgress<ArchiveExtractionProgress>
    {
        public void Report(ArchiveExtractionProgress value) => report(value);
    }
}
