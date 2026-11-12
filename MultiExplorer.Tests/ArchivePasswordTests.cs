namespace MultiExplorer.Tests;

public sealed class ArchivePasswordTests : IDisposable
{
    [Fact]
    public void UnrelatedBoundsErrorsAreNotPasswordFailures()
    {
        var values = new List<int>();
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => values[1] = 0);
        Assert.False(ArchivePasswordException.IsDecryptionFailure(error));
        Assert.False(ArchivePasswordException.IsDecryptionFailure(new ArgumentOutOfRangeException("index")));
    }

    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.PasswordTests.").FullName;
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Archives", name);

    [Theory]
    [InlineData("Password.ZipCrypto.zip", "me-test", false)]
    [InlineData("Password.Aes.zip", "me-test", false)]
    [InlineData("Password.7z", "me-test", false)]
    [InlineData("Password.Stored.7z", "me-test", false)]
    [InlineData("Password.Headers.7z", "me-test", true)]
    [InlineData("Rar.encrypted_filesOnly.rar", "test", false)]
    [InlineData("Rar.encrypted_filesAndHeader.rar", "test", true)]
    [InlineData("Rar5.encrypted_filesOnly.rar", "test", false)]
    [InlineData("Rar5.encrypted_filesAndHeader.rar", "test", true)]
    [InlineData("Rar5.solid.encrypted_headers.rar", "test", true)]
    public async Task WrongPasswordCanBeRetriedThenReusedForExtraction(string name, string password, bool headers)
    {
        List<bool> prompts = [];
        using var session = new ArchivePasswordSession(error =>
        {
            prompts.Add(error.PasswordRejected);
            Assert.True(prompts.Count <= 3, error.Message);
            return prompts.Count == 1 ? "wrong-password" : password;
        });
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(Fixture(name), CancellationToken.None, session);
        Assert.NotEmpty(catalog.GetChildren(""));
        Assert.Equal(headers ? 2 : 0, prompts.Count);
        string all = Path.Combine(_root, "all");
        ArchiveExtractionResult result = await catalog.ExtractAsync(all, "", null, false, null, CancellationToken.None, session);
        Assert.Equal(new[] { false, true }, prompts);
        string[] files = Directory.GetFiles(all, "*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        Assert.Equal(files.Length, result.Extracted);
        Assert.Empty(Directory.GetFiles(all, ".multiexplorer-*.tmp", SearchOption.AllDirectories));
        string selectedFile = files.Order(StringComparer.OrdinalIgnoreCase).Last();
        string selectedKey = Path.GetRelativePath(all, selectedFile).Replace('\\', '/');
        string selected = Path.Combine(_root, "selected");
        result = await catalog.ExtractAsync(selected, "", [selectedKey], false, null, CancellationToken.None, session);
        Assert.Equal(1, result.Extracted);
        Assert.Equal(await File.ReadAllBytesAsync(selectedFile),
            await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(selected, "*", SearchOption.AllDirectories))));
        Assert.Equal(2, prompts.Count);
        if (name.StartsWith("Password.", StringComparison.Ordinal))
            Assert.Equal("Password-protected archive test content.", await File.ReadAllTextAsync(Path.Combine(all, "one.txt")));
    }

    [Theory]
    [InlineData("Password.ZipCrypto.zip")]
    [InlineData("Password.Aes.zip")]
    [InlineData("Password.7z")]
    [InlineData("Password.Stored.7z")]
    public async Task WrongPasswordAndCancelLeaveExistingFilesIntact(string name)
    {
        int prompts = 0;
        using var session = new ArchivePasswordSession(_ => ++prompts == 1 ? "wrong" : null);
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(Fixture(name), CancellationToken.None, session);
        string output = Path.Combine(_root, "output");
        Directory.CreateDirectory(output);
        string existing = Path.Combine(output, "one.txt");
        await File.WriteAllTextAsync(existing, "original");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.ExtractAsync(output,
            "", ["one.txt"], true, null, CancellationToken.None, session));
        Assert.Equal("original", await File.ReadAllTextAsync(existing));
        Assert.Single(Directory.GetFiles(output));
    }

    [Fact]
    public async Task CancelEncryptedHeadersDoesNotKeepArchiveLocked()
    {
        string archive = Path.Combine(_root, "headers.7z");
        File.Copy(Fixture("Password.Headers.7z"), archive);
        using var session = new ArchivePasswordSession(_ => null);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ArchiveCatalog.LoadAsync(archive, CancellationToken.None, session));
        File.Move(archive, archive + ".moved");
    }

    [Fact]
    public async Task RetryKeepsCompletedFilesAndCountsThemOnce()
    {
        string output = Path.Combine(_root, "output");
        int prompts = 0;
        using var session = new ArchivePasswordSession(_ =>
        {
            Assert.True(File.Exists(Path.Combine(output, "one.txt")));
            // Confirm that a successful earlier entry is not overwritten on retry.
            File.WriteAllText(Path.Combine(output, "one.txt"), "kept after retry");
            return ++prompts == 1 ? "wrong" : "me-test";
        });
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(Fixture("Password.Mixed.zip"), CancellationToken.None, session);
        ArchiveExtractionResult result = await catalog.ExtractAsync(output, "", null, true, null, CancellationToken.None, session);
        Assert.Equal(new ArchiveExtractionResult(2, 0), result);
        Assert.Equal(2, prompts);
        Assert.Equal("kept after retry", await File.ReadAllTextAsync(Path.Combine(output, "one.txt")));
        Assert.Equal("Second file for selected and solid extraction.", await File.ReadAllTextAsync(Path.Combine(output, "two.txt")));
    }

    [Fact]
    public async Task CancelAfterPartialExtractionKeepsCompletedFiles()
    {
        using var session = new ArchivePasswordSession(_ => null);
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(Fixture("Password.Mixed.zip"), CancellationToken.None, session);
        string output = Path.Combine(_root, "output");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.ExtractAsync(output, "", null,
            false, null, CancellationToken.None, session));
        Assert.Equal("Password-protected archive test content.", await File.ReadAllTextAsync(Path.Combine(output, "one.txt")));
        Assert.Single(Directory.GetFiles(output));
    }

    [Fact]
    public async Task NormalArchivesNeverPromptAndUnrelatedErrorsDoNotRetry()
    {
        using var session = new ArchivePasswordSession(_ => throw new InvalidOperationException("Unexpected password prompt"));
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(Fixture("7Zip.LZMA2.7z"), CancellationToken.None, session);
        await catalog.ExtractAsync(_root, "", null, false, null, CancellationToken.None, session);
        await Assert.ThrowsAsync<FileNotFoundException>(() => ArchiveCatalog.LoadAsync(Path.Combine(_root, "missing.zip"), CancellationToken.None, session));
    }

    public static IEnumerable<object[]> CreatedSevenZipCases() =>
        ArchiveCreationOptions.Methods(ArchiveCreationFormat.SevenZip)
            .SelectMany(method => new[] { 0, 1, 2, 3 }
                .Select(count => new object[] { (int)method, count }));

    [Theory]
    [MemberData(nameof(CreatedSevenZipCases))]
    public async Task CreatedSevenZipArchivesBrowseAndExtractWithoutPassword(int methodValue, int fileCount)
    {
        string input = Directory.CreateDirectory(Path.Combine(_root, "input")).FullName;
        string[] sources = Enumerable.Range(0, Math.Max(fileCount, 1))
            .Select(index => Path.Combine(input, $"file{index}.txt")).ToArray();
        foreach (string source in sources)
            await File.WriteAllTextAsync(source, fileCount == 0 || (fileCount == 3 && source == sources[0])
                ? string.Empty : $"Archive content for {Path.GetFileName(source)}.");
        string path = Path.Combine(_root, "created.7z");
        await new ArchiveCreationService().CreateAsync(sources, path,
            new ArchiveCreationOptions(ArchiveCreationFormat.SevenZip, (ArchiveCompressionMethod)methodValue),
            false, null, CancellationToken.None);
        using var session = new ArchivePasswordSession(_ =>
            throw new InvalidOperationException("A newly created unencrypted archive requested a password."));
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(path, CancellationToken.None, session);
        string output = Path.Combine(_root, "output");
        ArchiveExtractionResult result = await catalog.ExtractAsync(output, "", null, false, null,
            CancellationToken.None, session);
        Assert.Equal(new ArchiveExtractionResult(sources.Length, 0), result);
        foreach (string source in sources)
            Assert.Equal(await File.ReadAllBytesAsync(source),
                await File.ReadAllBytesAsync(Path.Combine(output, Path.GetFileName(source))));
        string selected = Path.Combine(_root, "selected");
        result = await catalog.ExtractAsync(selected, "", [Path.GetFileName(sources[^1])], false, null,
            CancellationToken.None, session);
        Assert.Equal(new ArchiveExtractionResult(1, 0), result);
        Assert.Equal(await File.ReadAllBytesAsync(sources[^1]),
            await File.ReadAllBytesAsync(Path.Combine(selected, Path.GetFileName(sources[^1]))));
        if (fileCount == 3)
        {
            string emptyOnly = Path.Combine(_root, "empty-only");
            result = await catalog.ExtractAsync(emptyOnly, "", [Path.GetFileName(sources[0])], false, null,
                CancellationToken.None, session);
            Assert.Equal(new ArchiveExtractionResult(1, 0), result);
            Assert.Equal(0, new FileInfo(Path.Combine(emptyOnly, Path.GetFileName(sources[0]))).Length);
        }
    }

    [Fact]
    public async Task DamagedUnencryptedSevenZipWithEmptyFilesDoesNotRequestPassword()
    {
        string empty = Path.Combine(_root, "empty.txt");
        string content = Path.Combine(_root, "content.txt");
        byte[] payload = System.Text.Encoding.UTF8.GetBytes("Unique unencrypted archive content for CRC verification.");
        await File.WriteAllBytesAsync(empty, []);
        await File.WriteAllBytesAsync(content, payload);
        string archive = Path.Combine(_root, "damaged.7z");
        await new ArchiveCreationService().CreateAsync([empty, content], archive,
            new ArchiveCreationOptions(ArchiveCreationFormat.SevenZip, ArchiveCompressionMethod.Store),
            false, null, CancellationToken.None);
        byte[] bytes = await File.ReadAllBytesAsync(archive);
        int offset = bytes.AsSpan().IndexOf(payload);
        Assert.True(offset >= 0, "The stored archive must contain the uncompressed test payload.");
        bytes[offset] ^= 0x20;
        await File.WriteAllBytesAsync(archive, bytes);
        int prompts = 0;
        using var session = new ArchivePasswordSession(_ => { prompts++; return null; });
        ArchiveCatalog catalog = await ArchiveCatalog.LoadAsync(archive, CancellationToken.None, session);
        string output = Directory.CreateDirectory(Path.Combine(_root, "output")).FullName;
        string existing = Path.Combine(output, "content.txt");
        await File.WriteAllTextAsync(existing, "Keep the existing file.");
        Exception? error = await Record.ExceptionAsync(() => catalog.ExtractAsync(output, "", ["content.txt"],
            true, null, CancellationToken.None, session));
        Assert.NotNull(error);
        Assert.IsNotType<ArchivePasswordException>(error);
        Assert.IsNotAssignableFrom<OperationCanceledException>(error);
        Assert.Equal(0, prompts);
        Assert.Equal("Keep the existing file.", await File.ReadAllTextAsync(existing));
        Assert.Empty(Directory.GetFiles(output, ".multiexplorer-*.tmp"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
