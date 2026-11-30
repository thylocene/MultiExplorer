extern alias OperationHost;
using System.Diagnostics;
using Xunit.Abstractions;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class FastPermanentDeleteTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
        "MultiExplorer.FastDelete.Tests", Guid.NewGuid().ToString("N"))).FullName;
    private readonly string? _previousStore = Environment.GetEnvironmentVariable(
        FileOperationStore.DirectoryOverrideEnvironmentVariable);
    private readonly ITestOutputHelper _output;

    public FastPermanentDeleteTests(ITestOutputHelper output)
    {
        _output = output;
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable,
            Path.Combine(_root, "operations"));
    }

    [OptionalFact("MULTIEXPLORER_DELETE_BENCHMARK=1")]
    [Trait("Category", "Performance")]
    public async Task ParallelDeleteBenchmarkAsync()
    {
        OptionalTestEnvironment.Require("MULTIEXPLORER_DELETE_BENCHMARK", "1");
        int[] workerCounts = [1, 2, 4, 8];
        var samples = new List<(int Workers, double Milliseconds)>();
        for (int round = 0; round < 3; round++)
        {
            for (int position = 0; position < workerCounts.Length; position++)
            {
                int workers = workerCounts[(position + round) % workerCounts.Length];
                string source = CreateLargeTree(120, 60);
                Host.FileOperationRequest request = Request([source]);
                Host.FileOperationState state = State(request);
                Host.FastPermanentDelete? plan = await Host.FastPermanentDelete.TryCreateAsync(request, state);
                Assert.NotNull(plan);
                var watch = Stopwatch.StartNew();
                await plan.DeleteAsync(state, default, null, workers);
                double elapsed = watch.Elapsed.TotalMilliseconds;
                Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
                Assert.Equal(state.TotalItems, state.CompletedItems);
                Assert.False(Directory.Exists(source));
                samples.Add((workers, elapsed));
                _output.WriteLine($"delete workers {workers}, round {round + 1}: {elapsed:F1} ms; {state.TotalItems} items");
            }
        }
        foreach (int workers in workerCounts)
        {
            double median = samples.Where(sample => sample.Workers == workers)
                .Select(sample => sample.Milliseconds).OrderBy(static value => value).ElementAt(1);
            _output.WriteLine($"median delete workers {workers}: {median:F1} ms");
        }
    }

    [Fact]
    public async Task HelperProcess_DeletesLargeTreeCountsFoldersAndPreservesSiblingsAsync()
    {
        string source = CreateTree();
        string sibling = Path.Combine(_root, "keep.txt");
        await File.WriteAllTextAsync(sibling, "keep");
        Host.FileOperationRequest request = Request([source]);
        Host.FileOperationStore.WriteRequest(request);
        using Process process = Process.Start(new ProcessStartInfo
        {
            FileName = OperationHostTestPaths.Executable,
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList = { "--request", Host.FileOperationStore.RequestPath(request.Id) },
        })!;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                Host.FileOperationStore.RequestCancellation(request.Id);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            }
        }
        Assert.False(Directory.Exists(source));
        Assert.Equal("keep", await File.ReadAllTextAsync(sibling));
        Host.FileOperationState? state = Host.FileOperationStore.TryReadState(Host.FileOperationStore.StatePath(request.Id));
        Assert.NotNull(state);
        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        Assert.True(state.UsedFastDelete);
        Assert.True(state.ItemCountIsComplete);
        Assert.Equal(261, state.TotalItems);
        Assert.Equal(261, state.CompletedItems);
        Assert.Equal(261, state.ProcessedItems);
        Assert.Equal(state.TotalWork, state.WorkCompleted);
        Assert.Equal(100, Host.OperationProgressMath.CalculatePercentage(state));
        Assert.False(File.Exists(Host.FileOperationStore.RequestPath(request.Id)));
    }

    [Fact]
    public async Task PlanningIsReadOnly_AndNewChildrenSurviveDeletionAsync()
    {
        string source = CreateTree();
        Host.FileOperationRequest request = Request([source]);
        var state = State(request);
        Host.FastPermanentDelete? plan = await Host.FastPermanentDelete.TryCreateAsync(request, state);
        Assert.NotNull(plan);
        Assert.Equal(240, Directory.GetFiles(source, "*", SearchOption.AllDirectories).Length);
        string added = Path.Combine(source, "folder-05", "unplanned.txt");
        await File.WriteAllTextAsync(added, "must survive");

        await Assert.ThrowsAsync<IOException>(() => plan.DeleteAsync(state));

        Assert.Equal("must survive", await File.ReadAllTextAsync(added));
        Assert.NotEqual(Host.FileOperationStatus.Completed, state.Status);
    }

    [Fact]
    public async Task LockedFile_PublishesActionableFailureWithoutDeletingItAsync()
    {
        string source = CreateTree();
        string locked = Path.Combine(source, "folder-00", "file-00.bin");
        Host.FileOperationRequest request = Request([source]);
        using var handle = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read);

        Host.FileOperationState state = await Host.FileOperationRunner.ExecuteAsync(request, false, null);

        Assert.True(File.Exists(locked));
        Assert.Equal(Host.FileOperationStatus.Failed, state.Status);
        Assert.Equal("Permanently delete files and folders", state.FailureStage);
        Assert.Equal(locked, state.CurrentItem);
        Assert.True(state.Result < 0);
        Assert.False(string.IsNullOrWhiteSpace(state.Error));
        Assert.Equal(Host.FileOperationStatus.Failed,
            Host.FileOperationStore.TryReadState(Host.FileOperationStore.StatePath(request.Id))!.Status);
    }

    [Theory]
    [InlineData((int)Host.FileOperationKind.Delete)]
    [InlineData((int)Host.FileOperationKind.Copy)]
    [InlineData((int)Host.FileOperationKind.Move)]
    public async Task OtherOperationKinds_NeverUsePermanentDeletionAsync(int kind)
    {
        string source = CreateTree();
        Host.FileOperationRequest request = Request([source]);
        request.Kind = (Host.FileOperationKind)kind;
        Assert.Null(await Host.FastPermanentDelete.TryCreateAsync(request, State(request)));
        Assert.Equal(240, Directory.GetFiles(source, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task ReadOnlyGitPackFiles_KeepFastDeletionAndPreserveUnselectedHardLinkAttributesAsync()
    {
        string source = CreateTree();
        string pack = Directory.CreateDirectory(Path.Combine(source, ".git", "objects", "pack")).FullName;
        string[] readOnlyFiles = [.. new[] { "idx", "pack", "rev" }
            .Select(extension => Path.Combine(pack, "pack-fixture." + extension))];
        foreach (string file in readOnlyFiles)
        {
            await File.WriteAllTextAsync(file, "keep the unselected hard link");
            File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Archive);
        }
        string survivor = new ShortcutCreationService().Create(new(readOnlyFiles[0], "keep.idx",
            ShortcutType.HardLink, _root));
        try
        {
            Host.FileOperationRequest request = Request([source]);
            var state = State(request);
            Host.FastPermanentDelete? plan = await Host.FastPermanentDelete.TryCreateAsync(request, state);
            Assert.NotNull(plan);
            Assert.All(readOnlyFiles, file => Assert.True(
                File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly)));

            await plan.DeleteAsync(state);

            Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
            Assert.True(state.UsedFastDelete);
            Assert.False(Directory.Exists(source));
            Assert.Equal(state.TotalItems, state.ProcessedItems);
            Assert.Equal("keep the unselected hard link", await File.ReadAllTextAsync(survivor));
            Assert.True(File.GetAttributes(survivor).HasFlag(FileAttributes.ReadOnly));
        }
        finally { ClearReadOnlyFixtureFiles([.. readOnlyFiles, survivor]); }
    }

    [Fact]
    public async Task LockedReadOnlyFile_FailsWithoutChangingItsAttributesOrRetryingThroughShellAsync()
    {
        string source = CreateTree();
        string file = Path.Combine(source, "folder-00", "file-00.bin");
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Archive);
        try
        {
            using var handle = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            Host.FileOperationState state = await Host.FileOperationRunner.ExecuteAsync(Request([source]), false, null);

            Assert.Equal(Host.FileOperationStatus.Failed, state.Status);
            Assert.True(state.UsedFastDelete);
            Assert.False(string.IsNullOrWhiteSpace(state.Error));
            Assert.True(File.Exists(file));
            Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly));
            Assert.True(state.CompletedItems < state.TotalItems);
        }
        finally { ClearReadOnlyFixtureFiles([file]); }
    }

    [Fact]
    public async Task FileMadeReadOnlyAfterPlanning_RemainsProtectedAsync()
    {
        string source = CreateTree();
        string file = Path.Combine(source, "folder-00", "file-00.bin");
        Host.FileOperationRequest request = Request([source]);
        var state = State(request);
        Host.FastPermanentDelete? plan = await Host.FastPermanentDelete.TryCreateAsync(request, state);
        Assert.NotNull(plan);
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Archive);
        try
        {
            await Assert.ThrowsAsync<IOException>(() => plan.DeleteAsync(state));
            Assert.True(File.Exists(file));
            Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly));
            Assert.NotEqual(Host.FileOperationStatus.Completed, state.Status);
        }
        finally { ClearReadOnlyFixtureFiles([file]); }
    }

    [Fact]
    public async Task ReadOnlyFileBeyondLegacyPathLimit_UsesFastDeletionAsync()
    {
        string source = CreateTree();
        string parent = source;
        while (parent.Length < 300)
            parent = Directory.CreateDirectory(Path.Combine(parent, new string('d', 55))).FullName;
        string file = Path.Combine(parent, "readonly.pack");
        await File.WriteAllTextAsync(file, "long path fixture");
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Archive);
        try
        {
            Host.FileOperationState state = await Host.FileOperationRunner.ExecuteAsync(Request([source]), false, null);
            Assert.True(state.UsedFastDelete);
            Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
            Assert.False(Directory.Exists(source));
        }
        finally { ClearReadOnlyFixtureFiles([file]); }
    }

    [Theory]
    [InlineData((int)FileAttributes.ReadOnly, true)]
    [InlineData((int)FileAttributes.System, false)]
    [InlineData((int)FileAttributes.System, true)]
    public async Task ProtectedItem_RejectsEntireFastPlanBeforeDeletionAsync(int attribute, bool directory)
    {
        string source = CreateTree();
        string path = directory ? Path.Combine(source, "folder-00")
            : Path.Combine(source, "folder-00", "file-00.bin");
        FileAttributes original = File.GetAttributes(path);
        File.SetAttributes(path, original | (FileAttributes)attribute);
        try
        {
            Host.FileOperationRequest request = Request([source]);
            Assert.Null(await Host.FastPermanentDelete.TryCreateAsync(request, State(request)));
            Assert.Equal(240, Directory.GetFiles(source, "*", SearchOption.AllDirectories).Length);
        }
        finally { File.SetAttributes(path, original); }
    }

    [Fact]
    public async Task SmallDuplicateOverlappingRootAndRemoteSelections_RetainShellPathAsync()
    {
        string source = CreateTree();
        string file = Path.Combine(source, "folder-00", "file-00.bin");
        string[][] selections =
        [
            [file], [source, source], [source, Path.Combine(source, "folder-00")],
            [Path.GetPathRoot(source)!], [@"\\unreachable-test-server\share\folder"],
        ];
        foreach (string[] selection in selections)
        {
            Host.FileOperationRequest request = Request(selection);
            Assert.Null(await Host.FastPermanentDelete.TryCreateAsync(request, State(request)));
        }
        Assert.Equal(240, Directory.GetFiles(source, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task JunctionInSelectionOrAncestor_RejectsPlanAndPreservesTargetAsync()
    {
        string source = CreateTree();
        string target = Directory.CreateDirectory(Path.Combine(_root, "outside-selection")).FullName;
        string sentinel = Path.Combine(target, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "keep");
        string link = Path.Combine(source, "junction");
        await CreateJunctionAsync(link, target);
        try
        {
            foreach (string selection in new[] { source, sentinel.Replace(target, link) })
            {
                Host.FileOperationRequest request = Request([selection]);
                Assert.Null(await Host.FastPermanentDelete.TryCreateAsync(request, State(request)));
            }
            Assert.Equal("keep", await File.ReadAllTextAsync(sentinel));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public async Task FolderReplacedByJunctionAfterScan_DoesNotDeleteTargetContentsAsync()
    {
        string source = CreateTree();
        Host.FileOperationRequest request = Request([source]);
        var state = State(request);
        Host.FastPermanentDelete? plan = await Host.FastPermanentDelete.TryCreateAsync(request, state);
        Assert.NotNull(plan);
        string moved = Path.Combine(_root, "original-source");
        VerifyFixturePath(source);
        VerifyFixturePath(moved);
        Directory.Move(source, moved);
        string target = Directory.CreateDirectory(Path.Combine(_root, "target")).FullName;
        // Use the full original subtree as the target so every planned pathname
        // resolves to an ordinary file through the new junction.
        string targetTree = Path.Combine(target, "tree");
        VerifyFixturePath(targetTree);
        Directory.Move(moved, targetTree);
        await CreateJunctionAsync(source, targetTree);
        try
        {
            await Assert.ThrowsAsync<IOException>(() => plan.DeleteAsync(state));
            Assert.Equal(240, Directory.GetFiles(targetTree, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(0, state.CompletedItems);
        }
        finally { Directory.Delete(source); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PauseThenResumeOrCancel_HonorsControlsBeforeDeletingAsync(bool cancel)
    {
        string source = CreateTree();
        Host.FileOperationRequest request = Request([source]);
        var state = State(request);
        Host.FastPermanentDelete? plan = await Host.FastPermanentDelete.TryCreateAsync(request, state);
        Assert.NotNull(plan);
        Host.FileOperationStore.RequestPause(request.Id);
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task deletion = plan.DeleteAsync(state, timeout.Token, snapshot =>
        {
            if (snapshot.Status == Host.FileOperationStatus.Paused) paused.TrySetResult();
        });
        try
        {
            await paused.Task.WaitAsync(timeout.Token);
            Assert.Equal(0, state.CompletedItems);
            Assert.Equal(240, Directory.GetFiles(source, "*", SearchOption.AllDirectories).Length);
            if (cancel)
            {
                Host.FileOperationStore.RequestCancellation(request.Id);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => deletion);
                Assert.Equal(240, Directory.GetFiles(source, "*", SearchOption.AllDirectories).Length);
            }
            else
            {
                Host.FileOperationStore.RequestResume(request.Id);
                await deletion;
                Assert.False(Directory.Exists(source));
                Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
            }
        }
        finally
        {
            timeout.Cancel();
            try { await deletion; }
            catch (OperationCanceledException) { /* Expected when cancelling a paused test operation. */ }
        }
    }

    [Fact]
    public async Task CancellationBeforeScan_ReportsCancellationAndPreservesSelectionAsync()
    {
        string source = CreateTree();
        Host.FileOperationRequest request = Request([source]);
        Host.FileOperationStore.RequestCancellation(request.Id);

        Host.FileOperationState state = await Host.FileOperationRunner.ExecuteAsync(request, false, null);

        Assert.Equal(Host.FileOperationStatus.Cancelled, state.Status);
        Assert.True(state.Aborted);
        Assert.Equal(0, state.CompletedItems);
        Assert.Equal(240, Directory.GetFiles(source, "*", SearchOption.AllDirectories).Length);
    }

    private string CreateTree()
    {
        string source = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        for (int index = 0; index < 20; index++)
        {
            string folder = Directory.CreateDirectory(Path.Combine(source, $"folder-{index:D2}")).FullName;
            for (int file = 0; file < 12; file++)
                File.WriteAllText(Path.Combine(folder, $"file-{file:D2}.bin"), "test");
        }
        return source;
    }

    private string CreateLargeTree(int folders, int filesPerFolder)
    {
        string source = Directory.CreateDirectory(Path.Combine(_root, $"bench-{Guid.NewGuid():N}")).FullName;
        for (int index = 0; index < folders; index++)
        {
            string folder = Directory.CreateDirectory(Path.Combine(source, $"folder-{index:D3}")).FullName;
            for (int file = 0; file < filesPerFolder; file++)
                File.WriteAllText(Path.Combine(folder, $"file-{file:D3}.bin"), "test");
        }
        return source;
    }

    private void ClearReadOnlyFixtureFiles(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            VerifyFixturePath(path);
            if (File.Exists(path))
                File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        }
    }

    private static Host.FileOperationRequest Request(string[] sources) => new()
    {
        Id = Guid.NewGuid(), Kind = Host.FileOperationKind.DeletePermanently,
        Sources = sources, CreatedUtc = DateTime.UtcNow,
    };

    private static Host.FileOperationState State(Host.FileOperationRequest request) => new()
    {
        Id = request.Id, Kind = request.Kind, Status = Host.FileOperationStatus.Running,
        CreatedUtc = request.CreatedUtc,
    };

    private async Task CreateJunctionAsync(string link, string target)
    {
        VerifyFixturePath(link);
        VerifyFixturePath(target);
        using Process process = Process.Start(new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("ComSpec")!,
            Arguments = $"/d /c mklink /J \"{link}\" \"{target}\"",
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        })!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
    }

    private void VerifyFixturePath(string path) => Assert.True(
        Path.GetFullPath(path).StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
        "Test filesystem operations must remain inside the generated fixture.");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, _previousStore);
        string expectedParent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "MultiExplorer.FastDelete.Tests"));
        Assert.Equal(expectedParent, Path.GetDirectoryName(Path.GetFullPath(_root)));
        Directory.Delete(_root, recursive: true);
    }
}
