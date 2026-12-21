extern alias OperationHost;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Host = OperationHost::MultiExplorer;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class NetworkCopyIntegrationTests(ITestOutputHelper output)
{
    // Opt in with a disposable share directory. Every write and recursive
    // cleanup stays inside a new, uniquely named child of that directory.
    private const string RootVariable = "MULTIEXPLORER_NETWORK_COPY_TEST_ROOT";

    [OptionalFact(RootVariable)]
    [Trait("Category", "Integration")]
    public async Task Transfers_PreserveContentsTimesEmptyFoldersAndConflictChoicesAsync()
    {
        string share = OptionalTestEnvironment.Require(RootVariable);
        using var fixture = new NetworkFixture(share);
        string source = fixture.LocalDirectory("payload");
        byte[] block = new byte[1024 * 1024];
        new Random(42).NextBytes(block);
        for (int index = 0; index < 64; index++)
        {
            string directory = Directory.CreateDirectory(Path.Combine(source, $"folder-{index / 8:D2}", "empty")).Parent!.FullName;
            await File.WriteAllBytesAsync(Path.Combine(directory, $"file-{index:D3}.bin"), block.AsMemory(0, 16 * 1024).ToArray());
        }
        for (int index = 0; index < 2; index++)
        {
            await using var file = new FileStream(Path.Combine(source, $"large-{index}.bin"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, block.Length, FileOptions.Asynchronous);
            for (int chunk = 0; chunk < 48; chunk++) await file.WriteAsync(block);
        }
        DateTime modified = new(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(file, modified);
        Directory.SetLastWriteTimeUtc(source, modified);

        string upload = fixture.RemoteDirectory("upload");
        await CopyAsync(source, upload, fast: true);
        string remoteSource = Path.Combine(upload, "payload");
        await AssertTreeAsync(source, remoteSource);
        foreach (string destination in new[] { fixture.LocalDirectory("download"), fixture.RemoteDirectory("within-share") })
        {
            await CopyAsync(remoteSource, destination, fast: true);
            await AssertTreeAsync(source, Path.Combine(destination, "payload"));
        }

        string conflictSource = fixture.LocalDirectory("conflicts");
        string conflictTarget = fixture.RemoteDirectory("conflicts");
        foreach (string name in new[] { "replace.txt", "skip.txt", "both.txt" })
        {
            await File.WriteAllTextAsync(Path.Combine(conflictSource, name), "source " + name);
            await File.WriteAllTextAsync(Path.Combine(conflictTarget, name), "destination " + name);
        }
        Host.FileOperationRequest request = Request(conflictSource, conflictTarget);
        request.Sources = Directory.GetFiles(conflictSource);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        var selection = new Host.CopyConflictSelection(plan);
        for (int row = 0; row < selection.Items.Count; row++)
        {
            string name = Path.GetFileName(selection.Items[row].Source.FullPath);
            selection.Select(row, source: true, selected: name != "skip.txt");
            selection.Select(row, source: false, selected: name == "both.txt");
        }
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        await Host.FastFileOperation.CopyAsync(request, selection.CreatePlan(), Host.CopyConflictChoice.ChoosePerFile, state);
        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        Assert.Equal("source replace.txt", await File.ReadAllTextAsync(Path.Combine(conflictTarget, "replace.txt")));
        Assert.Equal("destination skip.txt", await File.ReadAllTextAsync(Path.Combine(conflictTarget, "skip.txt")));
        Assert.Equal("destination both.txt", await File.ReadAllTextAsync(Path.Combine(conflictTarget, "both.txt")));
        string duplicate = Directory.GetFiles(conflictTarget, "both*.txt").Single(path => Path.GetFileName(path) != "both.txt");
        Assert.Equal("source both.txt", await File.ReadAllTextAsync(duplicate));

        // Shares without named streams must go through the Shell before any
        // writes if a local source has an alternate stream to preserve.
        if (!plan.PathProfile!.DestinationSupportsNamedStreams)
        {
            string streamed = Path.Combine(conflictSource, "streamed.txt");
            await File.WriteAllTextAsync(streamed, "main data");
            await File.WriteAllTextAsync(streamed + ":copy-test", "alternate data");
            Host.CopyPlan streamPlan = await Host.CopyPreflight.ScanAsync(Request(streamed, conflictTarget), _ => { }, default);
            Assert.True(streamPlan.RequiresShellCopy);
            Assert.False(File.Exists(Path.Combine(conflictTarget, "streamed.txt")));
        }
    }

    [OptionalFact(RootVariable)]
    [Trait("Category", "Integration")]
    public async Task WideFolderMerge_PreservesUnrelatedFilesAndReviewChoicesAsync()
    {
        using var fixture = new NetworkFixture(OptionalTestEnvironment.Require(RootVariable));
        string source = fixture.LocalDirectory("payload");
        string destination = fixture.RemoteDirectory("merge");
        string merged = Directory.CreateDirectory(Path.Combine(destination, "payload")).FullName;
        for (int index = 0; index < 256; index++)
            await File.WriteAllTextAsync(Path.Combine(merged, $"aaa-unrelated-{index:D3}.txt"), $"original-{index}");
        foreach (string name in new[] { "zzz-replace.txt", "zzz-skip.txt", "zzz-both.txt" })
        {
            await File.WriteAllTextAsync(Path.Combine(source, name), "source " + name);
            await File.WriteAllTextAsync(Path.Combine(merged, name), "target " + name);
            File.SetLastWriteTimeUtc(Path.Combine(source, name), new DateTime(2021, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(Path.Combine(merged, name), new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        }
        Directory.CreateDirectory(Path.Combine(source, "new", "empty"));
        await File.WriteAllTextAsync(Path.Combine(source, "new", "child.txt"), "new child");
        Host.FileOperationRequest request = Request(source, destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.Equal(3, plan.Conflicts);
        var selection = new Host.CopyConflictSelection(plan);
        for (int row = 0; row < selection.Items.Count; row++)
        {
            string name = Path.GetFileName(selection.Items[row].Source.FullPath);
            selection.Select(row, source: true, selected: name != "zzz-skip.txt");
            selection.Select(row, source: false, selected: name == "zzz-both.txt");
        }
        Host.CopyPlan reviewed = selection.CreatePlan();
        Assert.True(Host.FastFileOperation.CanExecute(request, reviewed));
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        await Host.FastFileOperation.CopyAsync(request, reviewed, Host.CopyConflictChoice.ChoosePerFile, state);
        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        Assert.Equal(reviewed.GetMetrics(Host.CopyConflictChoice.ChoosePerFile).ItemCount, state.CompletedItems);
        Assert.Equal("source zzz-replace.txt", await File.ReadAllTextAsync(Path.Combine(merged, "zzz-replace.txt")));
        Assert.Equal("target zzz-skip.txt", await File.ReadAllTextAsync(Path.Combine(merged, "zzz-skip.txt")));
        Assert.Equal("target zzz-both.txt", await File.ReadAllTextAsync(Path.Combine(merged, "zzz-both.txt")));
        Assert.Equal("source zzz-both.txt", await File.ReadAllTextAsync(Path.Combine(merged, "zzz-both (2).txt")));
        Assert.Equal("new child", await File.ReadAllTextAsync(Path.Combine(merged, "new", "child.txt")));
        Assert.True(Directory.Exists(Path.Combine(merged, "new", "empty")));
        for (int index = 0; index < 256; index++)
            Assert.Equal($"original-{index}", await File.ReadAllTextAsync(Path.Combine(merged, $"aaa-unrelated-{index:D3}.txt")));
    }

    [OptionalFact(RootVariable)]
    [Trait("Category", "Integration")]
    public async Task HelperProcess_UsesNetworkFastCopyAsync()
    {
        string share = OptionalTestEnvironment.Require(RootVariable);
        using var fixture = new NetworkFixture(share);
        string source = Path.Combine(fixture.LocalRoot, "broker.txt");
        await File.WriteAllTextAsync(source, "network operation broker");
        var request = new FileOperationRequest
        {
            Id = Guid.NewGuid(), Kind = FileOperationKind.Copy, UseFastLocalCopy = true,
            Sources = [source], Destination = fixture.RemoteDirectory("broker"), CreatedUtc = DateTime.UtcNow,
        };
        FileOperationStore.WriteRequest(request);
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = OperationHostTestPaths.Executable,
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "--request", FileOperationStore.RequestPath(request.Id) },
        });
        Assert.NotNull(process);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        Assert.Equal(0, process.ExitCode);
        FileOperationState? state = FileOperationStore.TryReadState(FileOperationStore.StatePath(request.Id));
        Assert.NotNull(state);
        Assert.Equal(FileOperationStatus.Completed, state.Status);
        Assert.True(state.UsedFastCopy, $"The broker fell back to Shell: {state.Error}");
        Assert.Equal("network operation broker", await File.ReadAllTextAsync(Path.Combine(request.Destination, "broker.txt")));
    }

    [OptionalFact(RootVariable, "MULTIEXPLORER_NETWORK_COPY_BENCHMARK=1")]
    [Trait("Category", "Integration")]
    [Trait("Category", "Performance")]
    public async Task NetworkCopyBenchmarkAsync()
    {
        string share = OptionalTestEnvironment.Require(RootVariable);
        OptionalTestEnvironment.Require("MULTIEXPLORER_NETWORK_COPY_BENCHMARK", "1");
        using var fixture = new NetworkFixture(share);
        string small = fixture.LocalDirectory("small");
        byte[] block = new byte[1024 * 1024];
        new Random(42).NextBytes(block);
        for (int index = 0; index < 500; index++)
        {
            string directory = Directory.CreateDirectory(Path.Combine(small, $"folder-{index / 25:D2}", "empty")).Parent!.FullName;
            await File.WriteAllBytesAsync(Path.Combine(directory, $"{index:D3}.bin"), block.AsMemory(0, 8 * 1024).ToArray());
        }
        string large = Path.Combine(fixture.LocalRoot, "large.bin");
        await using (var file = new FileStream(large, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, block.Length, FileOptions.Asynchronous))
        {
            for (int index = 0; index < 128; index++) await file.WriteAsync(block);
        }
        foreach (string localSource in new[] { small, large })
        {
            string label = Path.GetFileName(localSource);
            string seed = fixture.RemoteDirectory("seed-" + label);
            await CopyAsync(localSource, seed, fast: true);
            string remoteSource = Path.Combine(seed, label);
            foreach (string direction in new[] { "upload", "download", "within-share" })
            {
                foreach (bool fast in new[] { false, true })
                {
                    string folder = $"{label}-{direction}-{fast}";
                    string destination = direction == "download" ? fixture.LocalDirectory(folder) : fixture.RemoteDirectory(folder);
                    await CopyAsync(direction == "upload" ? localSource : remoteSource, destination, fast);
                }
            }
        }
    }

    private async Task CopyAsync(string source, string destination, bool fast)
    {
        Host.FileOperationRequest request = Request(source, destination);
        request.UseFastLocalCopy = fast;
        var watch = Stopwatch.StartNew();
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        double scan = watch.Elapsed.TotalMilliseconds;
        Host.FileOperationState state;
        if (fast)
        {
            Assert.True(plan.PathProfile?.UsesNetwork);
            Assert.True(Host.FastFileOperation.CanExecute(request, plan),
                $"Fast network copy was rejected: source {source}; destination {destination}; requires Shell {plan.RequiresShellCopy}");
            output.WriteLine($"Share streams: source {plan.PathProfile!.SourceSupportsNamedStreams(source)}, destination {plan.PathProfile.DestinationSupportsNamedStreams}");
            state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
            await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state);
        }
        else state = await ExecuteShellAsync(request, plan);
        double total = watch.Elapsed.TotalMilliseconds;
        Assert.True(state.Status == Host.FileOperationStatus.Completed, $"{state.Status}: {state.FailureStage}: {state.Error}");
        Assert.Equal(plan.Metrics.ItemCount, state.CompletedItems);
        output.WriteLine($"{Path.GetFileName(source)} => {Path.GetFileName(destination)}; {(fast ? "fast" : "Shell")}: "
            + $"scan {scan:F1} ms; transfer {total - scan:F1} ms; total {total:F1} ms");
    }

    private static Host.FileOperationRequest Request(string source, string destination) => new()
    {
        Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy, UseFastLocalCopy = true,
        Sources = [source], Destination = destination, CreatedUtc = DateTime.UtcNow,
    };

    private static async Task AssertTreeAsync(string source, string destination)
    {
        string[] relativeDirectories = Directory.GetDirectories(source, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(source, path)).Order().ToArray();
        Assert.Equal(relativeDirectories, Directory.GetDirectories(destination, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(destination, path)).Order().ToArray());
        string[] files = Directory.GetFiles(source, "*", SearchOption.AllDirectories);
        Assert.Equal(files.Length, Directory.GetFiles(destination, "*", SearchOption.AllDirectories).Length);
        foreach (string file in files)
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            await using var original = File.OpenRead(file);
            await using var copied = File.OpenRead(target);
            Assert.Equal(await SHA256.HashDataAsync(original), await SHA256.HashDataAsync(copied));
            Assert.InRange((File.GetLastWriteTimeUtc(file) - File.GetLastWriteTimeUtc(target)).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(2));
        }
        Assert.InRange((Directory.GetLastWriteTimeUtc(source) - Directory.GetLastWriteTimeUtc(destination)).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(2));
    }

    private static Task<Host.FileOperationState> ExecuteShellAsync(Host.FileOperationRequest request, Host.CopyPlan plan)
    {
        var completion = new TaskCompletionSource<Host.FileOperationState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            int result = OleInitialize(IntPtr.Zero);
            try
            {
                Marshal.ThrowExceptionForHR(result);
                completion.SetResult(Host.ShellFileOperation.Execute(request, showNativeProgressDialog: false, copyPlan: plan));
            }
            catch (Exception ex) { completion.SetException(ex); }
            finally { if (result >= 0) OleUninitialize(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private sealed class NetworkFixture : IDisposable
    {
        private readonly string _share;
        private readonly string _child = "MultiExplorer.NetworkCopy.Tests." + Guid.NewGuid().ToString("N");
        private readonly string _localBase = Path.Combine(Path.GetTempPath(), "MultiExplorer.NetworkCopy.Tests");
        private readonly string? _previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        internal string LocalRoot { get; }
        private string RemoteRoot { get; }

        internal NetworkFixture(string share)
        {
            _share = Path.TrimEndingDirectorySeparator(Path.GetFullPath(share));
            Assert.True(CopyPathProfile.IsSupportedShare(_share));
            Assert.True(Directory.Exists(_share), "The provided disposable network folder is unavailable.");
            LocalRoot = Directory.CreateDirectory(Path.Combine(_localBase, _child)).FullName;
            RemoteRoot = Path.Combine(_share, _child);
            Directory.CreateDirectory(RemoteRoot);
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(LocalRoot, "operations"));
        }

        internal string LocalDirectory(string name) => Directory.CreateDirectory(Path.Combine(LocalRoot, name)).FullName;
        internal string RemoteDirectory(string name) => Directory.CreateDirectory(Path.Combine(RemoteRoot, name)).FullName;

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, _previousStore);
            DeleteOwnedDirectory(RemoteRoot, _share);
            DeleteOwnedDirectory(LocalRoot, _localBase);
        }

        private void DeleteOwnedDirectory(string path, string parent)
        {
            string fullPath = Path.GetFullPath(path);
            string expected = Path.GetFullPath(Path.Combine(parent, _child));
            if (!string.Equals(fullPath, expected, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetDirectoryName(fullPath), Path.GetFullPath(parent), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refusing to clean up outside the isolated network-copy test directory.");
            if (Directory.Exists(fullPath)) Directory.Delete(fullPath, recursive: true);
        }
    }

    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
}
