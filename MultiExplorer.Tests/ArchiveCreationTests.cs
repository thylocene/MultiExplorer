using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace MultiExplorer.Tests;

public sealed class ArchiveCreationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.CreateArchive.").FullName;

    public static IEnumerable<object[]> CompressionCases() => Enum.GetValues<ArchiveCreationFormat>()
        .SelectMany(format => ArchiveCreationOptions.Methods(format).SelectMany(method => new[] { 1, 9 }
            .Select(level => new object[] { (int)format, (int)method, level })));

    [Theory]
    [MemberData(nameof(CompressionCases))]
    public async Task EveryMethodRoundTripsFilesFoldersUnicodeAndLiteralNames(int formatValue, int methodValue, int level)
    {
        var options = new ArchiveCreationOptions((ArchiveCreationFormat)formatValue, (ArchiveCompressionMethod)methodValue, level);
        string source = Path.Combine(_root, "input");
        Directory.CreateDirectory(Path.Combine(source, "folder", "empty"));
        string[] names = ["plain.txt", "folder/文書 café.txt", "@other.zip", "-C"];
        byte[] content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Compression test — 文書\n", 400)));
        foreach (string name in names) await File.WriteAllBytesAsync(Path.Combine(source, name), content);
        string[] sources = Directory.GetFileSystemEntries(source);
        string targetFolder = Path.Combine(_root, "folder1", "folder2");
        string archive = Path.Combine(targetFolder, "résultat 文書" + options.Extension);
        Assert.False(Directory.Exists(Path.Combine(_root, "folder1")));
        await new ArchiveCreationService().CreateAsync(sources, archive, options, false, null, CancellationToken.None);
        Assert.True(Directory.Exists(targetFolder));
        Assert.True(new FileInfo(archive).Length > 0);
        string extracted = Path.Combine(_root, "extracted");
        if (options.Format == ArchiveCreationFormat.Tar && options.Method != ArchiveCompressionMethod.None)
        {
            byte[] bytes = await File.ReadAllBytesAsync(archive);
            byte[] magic = options.Method switch
            {
                ArchiveCompressionMethod.BZip2 => [0x42, 0x5A, 0x68],
                ArchiveCompressionMethod.Gzip => [0x1F, 0x8B],
                ArchiveCompressionMethod.XZ => [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0],
                _ => [0x28, 0xB5, 0x2F, 0xFD],
            };
            Assert.Equal(magic, bytes[..magic.Length]);
        }
        // Every output must be browsable and extractable in MultiExplorer.
        Assert.True(ArchiveCatalog.IsSupported(archive));
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(archive, CancellationToken.None);
        Assert.True(catalog.ContainsFolder("folder/empty"));
        Assert.Equal(["empty", "文書 café.txt"], catalog.GetChildren("folder").Select(item => item.Name));
        ArchiveExtractionResult result = await catalog.ExtractAsync(extracted, "", null, false, null, CancellationToken.None);
        Assert.Equal(names.Length, result.Extracted);
        Assert.DoesNotContain(catalog.GetChildren(""), item => item.Name == "input");
        Assert.True(Directory.Exists(Path.Combine(extracted, "folder", "empty")));
        foreach (string name in names)
        {
            Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(extracted, name)));
            Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(source, name)));
        }
        Assert.Empty(Directory.GetFiles(_root, ".MultiExplorer-*.tmp", SearchOption.AllDirectories));
        if (options.Format == ArchiveCreationFormat.Zip)
        {
            using ZipArchive zip = ZipFile.OpenRead(archive);
            ZipArchiveEntry file = zip.GetEntry("plain.txt")!;
            Assert.NotNull(file);
            if (options.Method == ArchiveCompressionMethod.Store) Assert.Equal(file.Length, file.CompressedLength);
            else Assert.True(file.CompressedLength < file.Length);
        }
    }

    [Fact]
    public async Task SelectionOnlyAndOverlappingRootsDoNotAddDuplicatesOrTheDestination()
    {
        string source = Path.Combine(_root, "folder");
        Directory.CreateDirectory(source);
        string selected = Path.Combine(source, "selected.txt");
        await File.WriteAllTextAsync(selected, "selected");
        string unrelated = Path.Combine(_root, "unrelated.txt");
        await File.WriteAllTextAsync(unrelated, "not selected");
        string archive = Path.Combine(source, "..output.zip");
        await File.WriteAllTextAsync(archive, "old archive should not be included");
        await new ArchiveCreationService().CreateAsync([source, selected, source], archive,
            ArchiveCreationOptions.Default(ArchiveCreationFormat.Zip), true, null, CancellationToken.None);
        using ZipArchive zip = ZipFile.OpenRead(archive);
        Assert.Single(zip.Entries.Where(entry => entry.FullName.EndsWith("selected.txt")));
        Assert.DoesNotContain(zip.Entries, entry => entry.FullName.Contains("output") || entry.FullName.Contains(".tmp") || entry.FullName.Contains("unrelated"));
    }

    [Fact]
    public async Task FailureCancellationAndDestinationRacesKeepExistingArchive()
    {
        string source = Path.Combine(_root, "source.txt");
        await File.WriteAllTextAsync(source, "original");
        string archive = Path.Combine(_root, "output.zip");
        await File.WriteAllTextAsync(archive, "existing archive");
        var service = new ArchiveCreationService();
        var options = ArchiveCreationOptions.Default(ArchiveCreationFormat.Zip);
        await Assert.ThrowsAsync<IOException>(() => service.CreateAsync([source], archive, options, false, null, CancellationToken.None));
        await Assert.ThrowsAsync<IOException>(() => service.CreateAsync([archive], archive, options, true, null, CancellationToken.None));
        Assert.True((await service.CreateAsync([source + ".missing"], archive, options, true, null, CancellationToken.None))?.HasErrors);
        Assert.Equal("existing archive", await File.ReadAllTextAsync(archive));
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress(message =>
        {
            if (message.Message.StartsWith("Compressing", StringComparison.Ordinal)) cancellation.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CreateAsync([source], archive, options, true, progress, cancellation.Token));
        Assert.Equal("existing archive", await File.ReadAllTextAsync(archive));
        File.Delete(archive);
        var competingWriter = new InlineProgress(message =>
        {
            if (message.Message.StartsWith("Finishing", StringComparison.Ordinal)) File.WriteAllText(archive, "created by another program");
        });
        await Assert.ThrowsAsync<IOException>(() => service.CreateAsync([source], archive, options, false, competingWriter, CancellationToken.None));
        Assert.Equal("created by another program", await File.ReadAllTextAsync(archive));
        Assert.Equal("original", await File.ReadAllTextAsync(source));
        Assert.Empty(Directory.GetFiles(_root, ".MultiExplorer-*.tmp"));
    }

    [Theory]
    [InlineData((int)ArchiveCreationFormat.Zip)]
    [InlineData((int)ArchiveCreationFormat.SevenZip)]
    [InlineData((int)ArchiveCreationFormat.Tar)]
    public async Task QuickArchiveFallsBackInsideSelectedFolderWhenItsParentDeniesNewFiles(int format)
    {
        DirectoryInfo parent = Directory.CreateDirectory(Path.Combine(_root, "protected-parent"));
        DirectoryInfo source = parent.CreateSubdirectory("selected");
        string payload = Path.Combine(source.FullName, "payload.txt");
        await File.WriteAllTextAsync(payload, "selected folder contents");
        ArchiveCreationOptions options = ArchiveCreationOptions.Default((ArchiveCreationFormat)format);
        string existingArchive = Path.Combine(source.FullName, parent.Name + options.Extension);
        await File.WriteAllTextAsync(existingArchive, "keep existing archive");
        Directory.CreateDirectory(Path.Combine(source.FullName, parent.Name + " (2)" + options.Extension));
        DirectorySecurity original = parent.GetAccessControl();
        try
        {
            DirectorySecurity restricted = parent.GetAccessControl();
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            restricted.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.CreateFiles,
                InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny));
            parent.SetAccessControl(restricted);
            Assert.Throws<UnauthorizedAccessException>(() =>
            {
                using var denied = File.Create(Path.Combine(parent.FullName, "denied.tmp"));
            });

            string archive = ArchiveCreationService.SuggestQuickDestination([source.FullName], options,
                appendDateTime: false);
            Assert.Equal(Path.Combine(source.FullName, parent.Name + " (3)" + options.Extension), archive);
            await new ArchiveCreationService().CreateAsync([source.FullName], archive, options,
                overwrite: false, progress: null, CancellationToken.None);

            ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(archive, CancellationToken.None);
            Assert.Contains(catalog.GetChildren(source.Name), item => item.Name == "payload.txt");
            Assert.DoesNotContain(catalog.GetChildren(source.Name), item => item.Name == Path.GetFileName(archive));
            Assert.Equal("selected folder contents", await File.ReadAllTextAsync(payload));
            Assert.Equal("keep existing archive", await File.ReadAllTextAsync(existingArchive));
            Assert.Empty(Directory.GetFiles(_root, ".MultiExplorer-*", SearchOption.AllDirectories));
        }
        finally
        {
            parent.SetAccessControl(original);
        }
    }

    [Fact]
    public async Task QuickArchiveKeepsWritableParentAndCapturedOutputFolder()
    {
        DirectoryInfo source = Directory.CreateDirectory(Path.Combine(_root, "selected"));
        await File.WriteAllTextAsync(Path.Combine(source.FullName, "payload.txt"), "contents");
        string currentFolder = Directory.CreateDirectory(Path.Combine(_root, "current")).FullName;
        ArchiveCreationOptions options = ArchiveCreationOptions.Default(ArchiveCreationFormat.Zip);

        string beside = ArchiveCreationService.SuggestQuickDestination([source.FullName], options);
        string captured = ArchiveCreationService.SuggestQuickDestination([source.FullName], options,
            outputFolder: currentFolder);

        Assert.Equal(_root, Path.GetDirectoryName(beside));
        Assert.Equal(currentFolder, Path.GetDirectoryName(captured));
        Assert.Empty(Directory.GetFiles(_root, ".MultiExplorer-*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SuggestedDestinationAvoidsExistingFilesAndFolders(bool appendDateTime)
    {
        string source = Path.Combine(_root, "report.txt");
        await File.WriteAllTextAsync(source, "report");
        var clock = new ArchiveNameClock();
        string archiveName = Path.GetFileName(_root) + (appendDateTime ? "-20261026-090807" : string.Empty);
        await File.WriteAllTextAsync(Path.Combine(_root, archiveName + ".zip"), "existing");
        Directory.CreateDirectory(Path.Combine(_root, archiveName + " (2).zip"));
        Assert.Equal(Path.Combine(_root, archiveName + " (3).zip"), ArchiveCreationService.SuggestDestination([source],
            ArchiveCreationOptions.Default(ArchiveCreationFormat.Zip), timeProvider: clock, appendDateTime: appendDateTime));
        string remembered = Path.Combine(_root, "remembered");
        Directory.CreateDirectory(remembered);
        await File.WriteAllTextAsync(Path.Combine(remembered, archiveName + ".zip"), "keep");
        Assert.Equal(Path.Combine(remembered, archiveName + " (2).zip"), ArchiveCreationService.SuggestDestination([source],
            ArchiveCreationOptions.Default(ArchiveCreationFormat.Zip), outputFolder: remembered, timeProvider: clock, appendDateTime: appendDateTime));
        Assert.Equal(Path.Combine(_root, archiveName + " (3).zip"), ArchiveCreationService.SuggestDestination([source],
            ArchiveCreationOptions.Default(ArchiveCreationFormat.Zip), outputFolder: "invalid-relative-folder", timeProvider: clock, appendDateTime: appendDateTime));
    }

    [Theory]
    [InlineData(0, 1, ".zip", true)]
    [InlineData(0, 1, ".zip", false)]
    [InlineData(1, 4, ".7z", true)]
    [InlineData(1, 4, ".7z", false)]
    [InlineData(2, 6, ".tar", true)]
    [InlineData(2, 6, ".tar", false)]
    [InlineData(2, 2, ".tar.bz2", true)]
    [InlineData(2, 2, ".tar.bz2", false)]
    [InlineData(2, 7, ".tar.gz", true)]
    [InlineData(2, 7, ".tar.gz", false)]
    [InlineData(2, 8, ".tar.xz", true)]
    [InlineData(2, 8, ".tar.xz", false)]
    [InlineData(2, 9, ".tar.zst", true)]
    [InlineData(2, 9, ".tar.zst", false)]
    public async Task SuggestedNamesUseParentFolderAndOptionalLocalTimestampForEveryFormat(
        int format, int method, string extension, bool appendDateTime)
    {
        string parent = Directory.CreateDirectory(Path.Combine(_root, "Photos")).FullName;
        string file = Path.Combine(parent, "report.txt");
        await File.WriteAllTextAsync(file, "report");
        string folder = Directory.CreateDirectory(Path.Combine(parent, "Selected folder")).FullName;
        var options = new ArchiveCreationOptions((ArchiveCreationFormat)format, (ArchiveCompressionMethod)method);
        var previousCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new("th-TH");
            string name = "Photos" + (appendDateTime ? "-20261026-090807" : string.Empty) + extension;
            foreach (string source in new[] { file, folder })
            {
                Assert.Equal(Path.Combine(parent, name),
                    ArchiveCreationService.SuggestDestination([source], options, timeProvider: new ArchiveNameClock(),
                        appendDateTime: appendDateTime));
                string elsewhere = Path.Combine(_root, "different output folder");
                Assert.Equal(Path.Combine(elsewhere, name),
                    ArchiveCreationService.SuggestDestination([source], options, outputFolder: elsewhere, timeProvider: new ArchiveNameClock(),
                        appendDateTime: appendDateTime));
            }
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previousCulture; }
    }

    private sealed class ArchiveNameClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 10, 26, 1, 8, 7, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone { get; } =
            TimeZoneInfo.CreateCustomTimeZone("Archive naming test", TimeSpan.FromHours(8), "Archive naming test", "Archive naming test");
    }

    public static IEnumerable<object[]> LongNameCases() => Enum.GetValues<ArchiveCreationFormat>()
        .SelectMany(format => ArchiveCreationOptions.Methods(format)
            .Select(method => new ArchiveCreationOptions(format, method)))
        .DistinctBy(options => options.Extension)
        .SelectMany(options => new[] { false, true }
            .Select(append => new object[] { (int)options.Format, (int)options.Method, append }));

    [Theory]
    [MemberData(nameof(LongNameCases))]
    public async Task LongParentNamesProduceCreatableUnicodeNamesThroughCollisionNumbers(
        int format, int method, bool appendDateTime)
    {
        // The surrogate pair straddles the first timestamped truncation boundary.
        string parentName = new string('q', 230) + "🗂" + new string('r', 23);
        string parent = Directory.CreateDirectory(Path.Combine(_root, parentName)).FullName;
        string source = Path.Combine(parent, "sample.txt");
        await File.WriteAllTextAsync(source, "source contents");
        var options = new ArchiveCreationOptions((ArchiveCreationFormat)format, (ArchiveCompressionMethod)method);
        var encoding = new UTF8Encoding(false, throwOnInvalidBytes: true);
        for (int number = 1; number <= 12; number++)
        {
            string destination = ArchiveCreationService.SuggestDestination([source], options,
                timeProvider: new ArchiveNameClock(), appendDateTime: appendDateTime);
            string name = Path.GetFileName(destination);
            Assert.InRange(name.Length, 1, 255);
            Assert.NotEmpty(encoding.GetBytes(name));
            string suffix = (appendDateTime ? "-20261026-090807" : string.Empty)
                + (number == 1 ? string.Empty : $" ({number})") + options.Extension;
            Assert.EndsWith(suffix, name, StringComparison.Ordinal);
            Assert.False(File.Exists(destination));
            // A real filesystem write catches invalid component lengths; checking
            // File.Exists alone incorrectly accepts those names as unused.
            await File.WriteAllTextAsync(destination, $"existing destination {number}");
            string changedFormatName = name[..^options.Extension.Length] + ".tar.zst";
            Assert.InRange(changedFormatName.Length, 1, 255);
        }
        Assert.Equal("source contents", await File.ReadAllTextAsync(source));
    }

    [Theory]
    [InlineData((int)ArchiveCreationFormat.Zip, false)]
    [InlineData((int)ArchiveCreationFormat.SevenZip, false)]
    [InlineData((int)ArchiveCreationFormat.Tar, false)]
    [InlineData((int)ArchiveCreationFormat.Zip, true)]
    [InlineData((int)ArchiveCreationFormat.SevenZip, true)]
    public async Task ArchivesFromLongParentNamesRoundTripWithTheGeneratedDestination(int format, bool forceFullPaths)
    {
        string parentName = new string('q', 230) + "🗂" + new string('r', 23);
        string parent = Directory.CreateDirectory(Path.Combine(_root, parentName)).FullName;
        string source = Path.Combine(parent, "sample.txt");
        await File.WriteAllTextAsync(source, "long-parent archive contents");
        ArchiveCreationOptions options = ArchiveCreationOptions.Default((ArchiveCreationFormat)format);
        string destination = ArchiveCreationService.SuggestDestination([source], options,
            timeProvider: new ArchiveNameClock());
        var service = forceFullPaths ? new ArchiveCreationService(_ => null) : new ArchiveCreationService();
        await service.CreateAsync([source], destination, options,
            false, null, CancellationToken.None);
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(destination, CancellationToken.None);
        Assert.Equal(["sample.txt"], catalog.GetChildren(string.Empty).Select(item => item.Name));
        string extracted = Path.Combine(_root, "extracted");
        await catalog.ExtractAsync(extracted, string.Empty, null, false, null, CancellationToken.None);
        Assert.Equal("long-parent archive contents", await File.ReadAllTextAsync(Path.Combine(extracted, "sample.txt")));
        Assert.Equal("long-parent archive contents", await File.ReadAllTextAsync(source));
    }

    [Theory]
    [InlineData((int)ArchiveCreationFormat.Zip)]
    [InlineData((int)ArchiveCreationFormat.SevenZip)]
    public async Task FullPathFallbackPreservesNestedDuplicateNamesAndExcludesArchiveAndUnselectedFiles(int format)
    {
        string sourceFolder = Directory.CreateDirectory(Path.Combine(_root, "input")).FullName;
        string first = Directory.CreateDirectory(Path.Combine(sourceFolder, "branch A")).FullName;
        string second = Directory.CreateDirectory(Path.Combine(sourceFolder, "branch B")).FullName;
        string selectedFolder = Directory.CreateDirectory(Path.Combine(sourceFolder, "selected folder", "empty")).Parent!.FullName;
        string firstFile = Path.Combine(first, "same.txt");
        string secondFile = Path.Combine(second, "same.txt");
        await File.WriteAllTextAsync(firstFile, "first contents");
        await File.WriteAllTextAsync(secondFile, "second contents");
        await File.WriteAllTextAsync(Path.Combine(selectedFolder, "child.txt"), "child contents");
        await File.WriteAllTextAsync(Path.Combine(sourceFolder, "unselected.txt"), "do not include");
        ArchiveCreationOptions options = ArchiveCreationOptions.Default((ArchiveCreationFormat)format);
        string destination = Path.Combine(selectedFolder, "output" + options.Extension);
        await File.WriteAllTextAsync(destination, "old archive");
        await new ArchiveCreationService(_ => null).CreateAsync(
            [firstFile, secondFile, selectedFolder, Path.Combine(selectedFolder, "child.txt")],
            destination, options, true, null, CancellationToken.None);
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(destination, CancellationToken.None);
        Assert.Equal(["branch A", "branch B", "selected folder"], catalog.GetChildren(string.Empty).Select(item => item.Name));
        Assert.True(catalog.ContainsFolder("selected folder/empty"));
        string extracted = Path.Combine(_root, "extracted");
        await catalog.ExtractAsync(extracted, string.Empty, null, false, null, CancellationToken.None);
        Assert.Equal("first contents", await File.ReadAllTextAsync(Path.Combine(extracted, "branch A", "same.txt")));
        Assert.Equal("second contents", await File.ReadAllTextAsync(Path.Combine(extracted, "branch B", "same.txt")));
        Assert.Equal("child contents", await File.ReadAllTextAsync(Path.Combine(extracted, "selected folder", "child.txt")));
        Assert.Equal(3, Directory.GetFiles(extracted, "*", SearchOption.AllDirectories).Length);
        Assert.Empty(Directory.GetFiles(_root, ".MultiExplorer-*.tmp*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task DestinationFolderCreationHonoursValidationCancellationAndExistingFiles()
    {
        string source = Path.Combine(_root, "source.txt");
        await File.WriteAllTextAsync(source, "original");
        string firstFolder = Path.Combine(_root, "folder1");
        string destination = Path.Combine(firstFolder, "folder2", "result.zip");
        var service = new ArchiveCreationService();
        var options = ArchiveCreationOptions.Default(ArchiveCreationFormat.Zip);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.CreateAsync([source], destination, options, false, null, cancelled.Token));
        Assert.False(Directory.Exists(firstFolder));
        Assert.True((await service.CreateAsync([source + ".missing"], destination, options, false, null, CancellationToken.None))?.HasErrors);
        Assert.False(Directory.Exists(firstFolder));
        await File.WriteAllTextAsync(firstFolder, "a file occupies the folder path");
        await Assert.ThrowsAnyAsync<IOException>(() =>
            service.CreateAsync([source], destination, options, false, null, CancellationToken.None));
        Assert.Equal("a file occupies the folder path", await File.ReadAllTextAsync(firstFolder));
        Assert.Equal("original", await File.ReadAllTextAsync(source));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 4)]
    [InlineData(2, 8)]
    [InlineData(2, 9)]
    public async Task CancellingAnActiveWriterKeepsSourcesAndExistingArchive(int format, int method)
    {
        string source = Path.Combine(_root, "large.bin");
        byte[] data = new byte[1024 * 1024];
        System.Security.Cryptography.RandomNumberGenerator.Fill(data);
        await using (var file = File.Create(source))
            for (int count = 0; count < 32; count++) await file.WriteAsync(data);
        var options = new ArchiveCreationOptions((ArchiveCreationFormat)format, (ArchiveCompressionMethod)method, 9);
        string archive = Path.Combine(_root, "existing" + options.Extension);
        await File.WriteAllTextAsync(archive, "keep existing archive");
        using var cancellation = new CancellationTokenSource();
        Task creation = new ArchiveCreationService().CreateAsync([source], archive, options, true, null, cancellation.Token);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!Directory.EnumerateFiles(_root, ".MultiExplorer-*.tmp").Any(path => new FileInfo(path).Length > 0))
            {
                Assert.False(creation.IsCompleted, "The writer completed before the cancellation checkpoint.");
                await Task.Delay(5, timeout.Token);
            }
        }
        finally { cancellation.Cancel(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => creation);
        Assert.Equal("keep existing archive", await File.ReadAllTextAsync(archive));
        Assert.Empty(Directory.GetFiles(_root, ".MultiExplorer-*"));
        // An exclusive open proves that the cancelled job released source handles.
        using var unlocked = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(32L * data.Length, unlocked.Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task LockedInputDoesNotSilentlyOmitFilesOrReplaceExistingArchive(int format)
    {
        string source = Path.Combine(_root, "locked.txt");
        await File.WriteAllTextAsync(source, "locked file");
        var options = ArchiveCreationOptions.Default((ArchiveCreationFormat)format);
        string archive = Path.Combine(_root, "existing" + options.Extension);
        await File.WriteAllTextAsync(archive, "keep existing archive");
        using var locked = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True((await new ArchiveCreationService().CreateAsync(
            [source], archive, options, true, null, CancellationToken.None))?.HasErrors);
        Assert.Equal("keep existing archive", await File.ReadAllTextAsync(archive));
        Assert.Empty(Directory.GetFiles(_root, ".MultiExplorer-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingTarInputKeepsTheCompletePreviousArchive(bool includeReadableInput)
    {
        string originalSource = Path.Combine(_root, "original.txt");
        await File.WriteAllTextAsync(originalSource, "Keep this archived content.");
        string archive = Path.Combine(_root, "existing.tar");
        var service = new ArchiveCreationService();
        var options = ArchiveCreationOptions.Default(ArchiveCreationFormat.Tar);
        Assert.Null(await service.CreateAsync([originalSource], archive, options, false, null, CancellationToken.None));
        byte[] original = await File.ReadAllBytesAsync(archive);
        string missing = Path.Combine(_root, "missing.txt");
        string[] selection = includeReadableInput ? [originalSource, missing] : [missing];
        OperationErrorAggregator? errors = await service.CreateAsync(selection, archive, options, true, null, CancellationToken.None);
        Assert.True(errors?.HasErrors);
        Assert.Equal(original, await File.ReadAllBytesAsync(archive));
        Assert.Empty(Directory.GetFiles(_root, ".MultiExplorer-*"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task LargeSelectionDoesNotDependOnCommandLineLength(int format)
    {
        string source = Path.Combine(_root, "many files");
        Directory.CreateDirectory(source);
        string[] paths = Enumerable.Range(0, 1000)
            .Select(index => Path.Combine(source, $"{index:D4} {new string('a', 100)} 文書.txt")).ToArray();
        foreach (string path in paths) await File.WriteAllTextAsync(path, "small file");
        var options = ArchiveCreationOptions.Default((ArchiveCreationFormat)format);
        string archive = Path.Combine(_root, "many" + options.Extension);
        await new ArchiveCreationService().CreateAsync(paths, archive, options, false, null, CancellationToken.None);
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(archive, CancellationToken.None);
        Assert.Equal(paths.Length, catalog.GetChildren("").Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task DirectoryLinksAreStoredWithoutTraversingTheirTargets(int format)
    {
        string source = Path.Combine(_root, "selected");
        Directory.CreateDirectory(source);
        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(outside, "not-selected.txt"), "outside");
        Directory.CreateSymbolicLink(Path.Combine(source, "link"), outside);
        Directory.CreateSymbolicLink(Path.Combine(source, "cycle"), source);
        var options = ArchiveCreationOptions.Default((ArchiveCreationFormat)format);
        string archive = Path.Combine(_root, "links" + options.Extension);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await new ArchiveCreationService().CreateAsync([source], archive, options, false, null, timeout.Token);
        using var input = File.OpenRead(archive);
        if (format == (int)ArchiveCreationFormat.Tar)
        {
            await using var reader = new System.Formats.Tar.TarReader(input);
            int links = 0;
            while (await reader.GetNextEntryAsync() is { } entry)
            {
                Assert.DoesNotContain("not-selected", entry.Name);
                if (entry.EntryType == System.Formats.Tar.TarEntryType.SymbolicLink) links++;
            }
            Assert.Equal(2, links);
        }
        else
        {
            using var reader = SharpCompress.Archives.ArchiveFactory.OpenArchive(input);
            Assert.Equal(3, reader.Entries.Count());
            Assert.DoesNotContain(reader.Entries, entry => entry.Key!.Contains("not-selected"));
        }
    }

    private sealed class InlineProgress(Action<ArchiveCreationProgress> action) : IProgress<ArchiveCreationProgress>
    {
        public void Report(ArchiveCreationProgress value) => action(value);
    }

    public void Dispose()
    {
        string full = Path.GetFullPath(_root);
        Assert.StartsWith(Path.GetTempPath(), full, StringComparison.OrdinalIgnoreCase);
        Directory.Delete(full, recursive: true);
    }
}
