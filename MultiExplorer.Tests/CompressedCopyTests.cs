extern alias OperationHost;
using System.Diagnostics;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class CompressedCopyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.CompressedCopy.").FullName;
    private readonly string? _previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);

    public CompressedCopyTests() => Environment.SetEnvironmentVariable(
        FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(_root, "operations"));

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ReplacementRetainsExplicitCompressionWhenItDiffersFromParent(bool compressedParent, bool readOnlySource)
    {
        string sourceDirectory = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        string source = Path.Combine(sourceDirectory, "same.txt");
        string contents = string.Concat(Enumerable.Repeat("Replacement contents.\n", 4096));
        await File.WriteAllTextAsync(source, contents);
        await File.WriteAllTextAsync(source + ":copy-test", "source stream");
        DateTime modified = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, modified);
        if (readOnlySource) File.SetAttributes(source, FileAttributes.ReadOnly | FileAttributes.Hidden);
        string destination = Directory.CreateDirectory(Path.Combine(_root, "destination")).FullName;
        if (compressedParent) await NtfsCompressionTests.CompressAsync(destination);
        string target = Path.Combine(destination, "same.txt");
        await File.WriteAllTextAsync(target, "previous destination");
        bool expectedCompression = !compressedParent;
        await NtfsCompressionTests.SetCompressionAsync(target, expectedCompression);
        try
        {
            Host.FileOperationRequest request = Request(source, destination);
            Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
            Assert.True(Host.FastFileOperation.CanExecute(request, plan));
            Assert.Equal(1, plan.Conflicts);
            var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
            await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Replace, state);
            Assert.Equal(contents, await File.ReadAllTextAsync(target));
            Assert.Equal("source stream", await File.ReadAllTextAsync(target + ":copy-test"));
            Assert.Equal(expectedCompression, File.GetAttributes(target).HasFlag(FileAttributes.Compressed));
            Assert.Equal(compressedParent, File.GetAttributes(destination).HasFlag(FileAttributes.Compressed));
            Assert.Equal(readOnlySource, File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly));
            Assert.Equal(readOnlySource, File.GetAttributes(target).HasFlag(FileAttributes.Hidden));
            Assert.Equal(modified, File.GetLastWriteTimeUtc(target));
            Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
            Assert.True(state.UsedFastCopy);
            Assert.Empty(Directory.GetFiles(destination, ".multiexplorer-copy-*.tmp"));
        }
        finally
        {
            foreach (string path in new[] { source, target })
                if (File.Exists(path)) File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InterruptedExplicitCompressionReplacementKeepsOriginalFile(bool compressedParent, bool callbackFailure)
    {
        string source = Path.Combine(_root, "source.bin");
        await File.WriteAllBytesAsync(source, new byte[2 * 1024 * 1024]);
        string destination = Directory.CreateDirectory(Path.Combine(_root, "destination")).FullName;
        if (compressedParent) await NtfsCompressionTests.CompressAsync(destination);
        string target = Path.Combine(destination, "target.bin");
        await File.WriteAllTextAsync(target, "original destination");
        await File.WriteAllTextAsync(target + ":original", "original stream");
        await NtfsCompressionTests.SetCompressionAsync(target, !compressedParent);
        bool cancelled = false;
        int reports = 0;
        var failure = new InvalidOperationException("A test progress callback failed.");
        void Copy() => NativeFileCopy.Copy(source, target, true, _ =>
        {
            reports++;
            if (callbackFailure) throw failure;
            cancelled = true;
        }, () => cancelled);
        if (callbackFailure) Assert.Same(failure, Assert.Throws<InvalidOperationException>(Copy));
        else Assert.ThrowsAny<OperationCanceledException>(Copy);
        Assert.True(reports > 0);
        Assert.Equal("original destination", await File.ReadAllTextAsync(target));
        Assert.Equal("original stream", await File.ReadAllTextAsync(target + ":original"));
        Assert.Equal(!compressedParent, File.GetAttributes(target).HasFlag(FileAttributes.Compressed));
        Assert.Empty(Directory.GetFiles(destination, ".multiexplorer-copy-*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewAndMergedFoldersKeepCompressionContentsStreamsAndTimes(bool merge)
    {
        string source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        Directory.CreateDirectory(Path.Combine(source, "nested", "empty"));
        string file = Path.Combine(source, "nested", "file.txt");
        await File.WriteAllTextAsync(file, string.Concat(Enumerable.Repeat("Compressed backup contents.\n", 4096)));
        await File.WriteAllTextAsync(file + ":copy-test", "alternate stream contents");
        await File.WriteAllBytesAsync(Path.Combine(source, "empty.txt"), []);
        DateTime created = new(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        DateTime modified = new(2022, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        File.SetCreationTimeUtc(file, created);
        File.SetLastWriteTimeUtc(file, modified);
        Directory.SetLastWriteTimeUtc(source, modified);
        string destination = Directory.CreateDirectory(Path.Combine(_root, "compressed")).FullName;
        await NtfsCompressionTests.CompressAsync(destination);
        if (merge) Directory.CreateDirectory(Path.Combine(destination, "source", "nested"));
        var request = Request(source, destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.False(plan.RequiresShellCopy);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state);
        string target = Path.Combine(destination, "source", "nested", "file.txt");
        Assert.Equal(await File.ReadAllBytesAsync(file), await File.ReadAllBytesAsync(target));
        Assert.Equal("alternate stream contents", await File.ReadAllTextAsync(target + ":copy-test"));
        Assert.Equal(created, File.GetCreationTimeUtc(target));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(target));
        Assert.True(Directory.Exists(Path.Combine(destination, "source", "nested", "empty")));
        Assert.Equal(0, new FileInfo(Path.Combine(destination, "source", "empty.txt")).Length);
        Assert.True(File.GetAttributes(target).HasFlag(FileAttributes.Compressed));
        Assert.All(Directory.GetDirectories(destination, "*", SearchOption.AllDirectories),
            path => Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.Compressed), path));
        if (!merge) Assert.Equal(modified, Directory.GetLastWriteTimeUtc(Path.Combine(destination, "source")));
        Assert.False(File.GetAttributes(file).HasFlag(FileAttributes.Compressed));
        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        Assert.True(state.UsedFastCopy);
        Assert.Equal(plan.Metrics.ItemCount, state.CompletedItems);
        Assert.Equal(plan.Metrics.TotalBytes, state.BytesCompleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingCompressedFilesRespectReplaceAndSkip(bool replace)
    {
        string source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        await File.WriteAllTextAsync(Path.Combine(source, "same.txt"), "new source contents");
        await File.WriteAllTextAsync(Path.Combine(source, "new.txt"), "new file");
        string destination = Directory.CreateDirectory(Path.Combine(_root, "compressed")).FullName;
        await NtfsCompressionTests.CompressAsync(destination);
        Directory.CreateDirectory(Path.Combine(destination, "source"));
        string target = Path.Combine(destination, "source", "same.txt");
        await File.WriteAllTextAsync(target, "previous destination contents");
        var request = Request(source, destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.Equal(1, plan.Conflicts);
        Assert.False(plan.RequiresShellCopy);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        var choice = replace ? Host.CopyConflictChoice.Replace : Host.CopyConflictChoice.Skip;
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        await Host.FastFileOperation.CopyAsync(request, plan, choice, state);
        Assert.Equal(replace ? "new source contents" : "previous destination contents", await File.ReadAllTextAsync(target));
        Assert.Equal("new file", await File.ReadAllTextAsync(Path.Combine(destination, "source", "new.txt")));
        Assert.True(File.GetAttributes(target).HasFlag(FileAttributes.Compressed));
        Assert.Equal(plan.GetMetrics(choice).ItemCount, state.CompletedItems);
        Assert.Empty(Directory.GetFiles(destination, ".multiexplorer-copy-*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PauseCanResumeOrCancelWithoutWritingIntoCompressedDestination(bool cancel)
    {
        string source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        await File.WriteAllTextAsync(Path.Combine(source, "file.txt"), "source contents");
        string destination = Directory.CreateDirectory(Path.Combine(_root, "compressed")).FullName;
        await NtfsCompressionTests.CompressAsync(destination);
        var request = Request(source, destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        FileOperationStore.RequestPause(request.Id);
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task copy = Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state,
            timeout.Token, snapshot => { if (snapshot.Status == Host.FileOperationStatus.Paused) paused.TrySetResult(); });
        await paused.Task.WaitAsync(timeout.Token);
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        if (cancel)
        {
            FileOperationStore.RequestCancellation(request.Id);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy.WaitAsync(timeout.Token));
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        }
        else
        {
            FileOperationStore.RequestResume(request.Id);
            await copy.WaitAsync(timeout.Token);
            Assert.Equal("source contents", await File.ReadAllTextAsync(Path.Combine(destination, "source", "file.txt")));
            Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompressedSourceFilesAndFoldersStillUseWindowsCopying(bool folder)
    {
        string source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        string file = Path.Combine(source, "file.txt");
        await File.WriteAllTextAsync(file, string.Concat(Enumerable.Repeat("source content", 4096)));
        await NtfsCompressionTests.CompressAsync(folder ? source : file);
        string destination = Directory.CreateDirectory(Path.Combine(_root, "destination")).FullName;
        var request = Request(source, destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.True(plan.RequiresShellCopy);
        Assert.False(Host.FastFileOperation.CanExecute(request, plan));
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    [Fact]
    public async Task CancelledNativeReplacementKeepsExistingCompressedFile()
    {
        string source = Path.Combine(_root, "source.bin");
        await File.WriteAllBytesAsync(source, new byte[8 * 1024 * 1024]);
        string destination = Directory.CreateDirectory(Path.Combine(_root, "compressed")).FullName;
        await NtfsCompressionTests.CompressAsync(destination);
        string target = Path.Combine(destination, "existing.bin");
        await File.WriteAllTextAsync(target, "keep the previous file");
        bool cancelled = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Run(() => Host.NativeFileCopy.Copy(
            source, target, true, _ => cancelled = true, () => cancelled)));
        Assert.Equal("keep the previous file", await File.ReadAllTextAsync(target));
        Assert.True(File.GetAttributes(target).HasFlag(FileAttributes.Compressed));
        Assert.Empty(Directory.GetFiles(destination, ".multiexplorer-copy-*.tmp"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SwitchControlsCompressedDestinationEligibility(bool enabled, bool existingFolder)
    {
        string source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        await File.WriteAllTextAsync(Path.Combine(source, "file.txt"), "new contents");
        string destination = Directory.CreateDirectory(Path.Combine(_root, "compressed")).FullName;
        await NtfsCompressionTests.CompressAsync(destination);
        if (existingFolder)
        {
            Directory.CreateDirectory(Path.Combine(destination, "source"));
            await File.WriteAllTextAsync(Path.Combine(destination, "source", "file.txt"), "existing contents");
        }
        var request = Request(source, destination);
        request.UseFastCopyForCompressedDestinations = enabled;
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.Equal(enabled, Host.FastFileOperation.CanExecute(request, plan));
        if (existingFolder) Assert.Equal(!enabled, plan.RequiresShellCopy);
        if (existingFolder)
            Assert.Equal("existing contents", await File.ReadAllTextAsync(Path.Combine(destination, "source", "file.txt")));
        else Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        request.UseFastLocalCopy = false;
        Assert.False(Host.FastFileOperation.CanExecute(request, plan));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HelperProcessHonorsSavedSwitchAndRetainsCompression(bool enabled)
    {
        string source = Path.Combine(_root, "source.txt");
        await File.WriteAllTextAsync(source, "copy switch helper test");
        string destination = Directory.CreateDirectory(Path.Combine(_root, "compressed")).FullName;
        await NtfsCompressionTests.CompressAsync(destination);
        var request = new FileOperationRequest
        {
            Id = Guid.NewGuid(), Kind = FileOperationKind.Copy, Sources = [source], Destination = destination,
            UseFastLocalCopy = true, UseFastCopyForCompressedDestinations = enabled, CreatedUtc = DateTime.UtcNow,
        };
        FileOperationStore.WriteRequest(request);
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(OperationHostTestPaths.Executable)
            {
                UseShellExecute = false, CreateNoWindow = true,
                ArgumentList = { "--request", FileOperationStore.RequestPath(request.Id) },
            },
        };
        Assert.True(process.Start());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        finally
        {
            if (!process.HasExited)
            {
                FileOperationStore.RequestCancellation(request.Id);
                using var cleanupTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await process.WaitForExitAsync(cleanupTimeout.Token);
            }
        }
        Assert.Equal(0, process.ExitCode);
        FileOperationState? state = FileOperationStore.TryReadState(FileOperationStore.StatePath(request.Id));
        Assert.NotNull(state);
        Assert.Equal(FileOperationStatus.Completed, state.Status);
        Assert.Equal(enabled, state.UsedFastCopy);
        string target = Path.Combine(destination, "source.txt");
        Assert.Equal("copy switch helper test", await File.ReadAllTextAsync(target));
        Assert.True(File.GetAttributes(target).HasFlag(FileAttributes.Compressed));
    }

    [Fact]
    public async Task DisablingCompressedDestinationOptionKeepsOrdinaryFastCopiesEligible()
    {
        string source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        await File.WriteAllTextAsync(Path.Combine(source, "file.txt"), "ordinary contents");
        string destination = Directory.CreateDirectory(Path.Combine(_root, "ordinary")).FullName;
        var request = Request(source, destination);
        request.UseFastCopyForCompressedDestinations = false;
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.False(plan.RequiresShellCopy);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
    }

    private static Host.FileOperationRequest Request(string source, string destination) => new()
    {
        Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy, Sources = [source],
        Destination = destination, UseFastLocalCopy = true, CreatedUtc = DateTime.UtcNow,
    };

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, _previousStore);
        string temporary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(_root)), temporary, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Refusing to remove an unexpected test directory.");
        Directory.Delete(_root, recursive: true);
    }
}

internal static class NtfsCompressionTests
{
    internal static Task CompressAsync(string path, CancellationToken cancellationToken = default) =>
        SetCompressionAsync(path, true, cancellationToken);

    internal static async Task SetCompressionAsync(string path, bool compressed, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "compact.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string argument in new[] { compressed ? "/C" : "/U", "/Q", path }) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        Assert.True(process.Start());
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        Assert.True(process.ExitCode == 0, (await output) + (await errors));
        Assert.Equal(compressed, File.GetAttributes(path).HasFlag(FileAttributes.Compressed));
    }
}
