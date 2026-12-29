extern alias OperationHost;
using System.Diagnostics;
using System.Text.Json;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class FastLocalMoveTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.FastMove.Tests.").FullName;
    private readonly string? _previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
    private string Destination => Path.Combine(_root, "destination");

    public FastLocalMoveTests()
    {
        Directory.CreateDirectory(Destination);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable,
            Path.Combine(_root, "operations"));
    }

    [Fact]
    public async Task HelperMovesLargeSelectionAndReportsActualCompletionAsync()
    {
        string[] paths = Enumerable.Range(0, 256).Select(i => Path.Combine(_root, $"folder-{i:D4}")).ToArray();
        foreach (string path in paths)
        {
            Directory.CreateDirectory(Path.Combine(path, "child", "empty"));
            await File.WriteAllTextAsync(Path.Combine(path, "child", "payload.txt"), Path.GetFileName(path));
        }
        string sibling = NewFile("unselected.txt");
        Host.FileOperationRequest request = Request(paths);
        Host.FileOperationStore.WriteRequest(request);
        using Process process = Process.Start(new ProcessStartInfo
        {
            FileName = OperationHostTestPaths.Executable, UseShellExecute = false,
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList = { "--request", Host.FileOperationStore.RequestPath(request.Id) },
        })!;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(timeout.Token);
            Assert.True(process.ExitCode == 0, "Operation helper exit " + process.ExitCode + ": "
                + JsonSerializer.Serialize(Host.FileOperationStore.TryReadState(Host.FileOperationStore.StatePath(request.Id))));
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
        Host.FileOperationState state = Host.FileOperationStore.TryReadState(Host.FileOperationStore.StatePath(request.Id))!;
        Assert.NotNull(state);
        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        Assert.True(state.UsedFastMove);
        Assert.Equal(256, state.CompletedItems);
        Assert.Equal(256, state.ProcessedItems);
        Assert.Equal(state.TotalWork, state.WorkCompleted);
        Assert.Equal(100, Host.OperationProgressMath.CalculatePercentage(state));
        Assert.False(state.ItemCountIsComplete);
        Assert.True(File.Exists(sibling));
        foreach (string path in paths)
        {
            Assert.False(Directory.Exists(path));
            string moved = Path.Combine(Destination, Path.GetFileName(path));
            Assert.Equal(Path.GetFileName(path), await File.ReadAllTextAsync(Path.Combine(moved, "child", "payload.txt")));
            Assert.True(Directory.Exists(Path.Combine(moved, "child", "empty")));
        }
    }

    [Fact]
    public async Task PlanningDoesNotMutateAndRenamePreservesContentsStreamsAndTimesAsync()
    {
        string file = NewFile("document.txt");
        await File.WriteAllTextAsync(file + ":metadata", "alternate-stream");
        DateTime modified = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, modified);
        string folder = Directory.CreateDirectory(Path.Combine(_root, "folder")).FullName;
        var request = Request([file, folder]);
        var state = State(request);
        Host.FastLocalMove plan = (await Host.FastLocalMove.TryCreateAsync(request, state))!;
        Assert.NotNull(plan);
        Assert.True(File.Exists(file));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Destination));
        // A directory rename includes its current contents without enumerating them.
        await File.WriteAllTextAsync(Path.Combine(folder, "added-after-planning.txt"), "preserve");
        await plan.MoveAsync(state);
        Assert.Equal("payload", await File.ReadAllTextAsync(Path.Combine(Destination, "document.txt")));
        Assert.Equal("alternate-stream", await File.ReadAllTextAsync(Path.Combine(Destination, "document.txt:metadata")));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(Path.Combine(Destination, "document.txt")));
        Assert.Equal("preserve", await File.ReadAllTextAsync(Path.Combine(Destination, "folder", "added-after-planning.txt")));
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("copy")]
    [InlineData("conflict")]
    [InlineData("readonly")]
    [InlineData("overlap")]
    [InlineData("duplicate-names")]
    [InlineData("selected-ancestor")]
    public async Task UnsupportedSelectionDeclinesBeforeChangingAnythingAsync(string scenario)
    {
        string file = NewFile("original.txt");
        var request = Request([file]);
        if (scenario == "disabled") request.UseFastLocalMove = false;
        if (scenario == "copy") request.Kind = Host.FileOperationKind.Copy;
        if (scenario == "conflict") await File.WriteAllTextAsync(Path.Combine(Destination, "original.txt"), "keep");
        if (scenario == "readonly") File.SetAttributes(file, FileAttributes.ReadOnly);
        if (scenario == "overlap")
        {
            request.Sources = [_root];
            request.Destination = Destination;
        }
        if (scenario == "duplicate-names")
        {
            string other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
            string duplicate = Path.Combine(other, "original.txt");
            await File.WriteAllTextAsync(duplicate, "other");
            request.Sources = [file, duplicate];
        }
        if (scenario == "selected-ancestor")
        {
            string parent = Directory.CreateDirectory(Path.Combine(_root, "parent")).FullName;
            string child = Path.Combine(parent, "child.txt");
            await File.WriteAllTextAsync(child, "child");
            request.Sources = [parent, child];
        }
        try
        {
            Assert.Null(await Host.FastLocalMove.TryCreateAsync(request, State(request)));
            Assert.Equal("payload", await File.ReadAllTextAsync(file));
            if (scenario == "conflict")
                Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(Destination, "original.txt")));
        }
        finally { File.SetAttributes(file, FileAttributes.Normal); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JunctionInSourceOrDestinationPathDeclinesWithoutFollowingItAsync(bool destination)
    {
        string target = Directory.CreateDirectory(Path.Combine(_root, "target")).FullName;
        string link = Path.Combine(_root, "junction");
        await CreateJunctionAsync(link, target);
        string file = NewFile("original.txt");
        await File.WriteAllTextAsync(Path.Combine(target, "inside.txt"), "keep");
        var request = destination ? Request([file]) : Request([Path.Combine(link, "inside.txt")]);
        if (destination) request.Destination = link;
        Assert.Null(await Host.FastLocalMove.TryCreateAsync(request, State(request)));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(target, "inside.txt")));
        Directory.Delete(link, recursive: false);
    }

    [Fact]
    public async Task NewConflictDoesNotOverwriteOrRetryPartiallyCompletedMoveAsync()
    {
        string first = NewFile("first.txt"), second = NewFile("second.txt");
        var request = Request([first, second]);
        var state = State(request);
        Host.FastLocalMove plan = (await Host.FastLocalMove.TryCreateAsync(request, state))!;
        Assert.NotNull(plan);
        await File.WriteAllTextAsync(Path.Combine(Destination, "second.txt"), "keep");
        await Assert.ThrowsAsync<IOException>(() => plan.MoveAsync(state));
        Assert.False(File.Exists(first));
        Assert.Equal("payload", await File.ReadAllTextAsync(Path.Combine(Destination, "first.txt")));
        Assert.Equal("payload", await File.ReadAllTextAsync(second));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(Destination, "second.txt")));
        Assert.Equal(1, state.CompletedItems);
        Assert.NotEqual(Host.FileOperationStatus.Completed, state.Status);
    }

    [Fact]
    public async Task LockedFilePublishesFailureWithoutLosingSourceAsync()
    {
        string source = NewFile("locked.txt");
        using var locked = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        var request = Request([source]);
        Host.FileOperationState state = await Host.FileOperationRunner.ExecuteAsync(request, false, null);
        Assert.Equal(Host.FileOperationStatus.Failed, state.Status);
        Assert.True(state.UsedFastMove);
        Assert.Equal("Move files and folders on the same drive", state.FailureStage);
        Assert.True(state.Result < 0);
        Assert.True(File.Exists(source));
        Assert.False(File.Exists(Path.Combine(Destination, "locked.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PausePreventsRenamesUntilResumeOrCancellationAsync(bool cancel)
    {
        string source = NewFile("paused.txt");
        var request = Request([source]);
        var state = State(request);
        Host.FastLocalMove plan = (await Host.FastLocalMove.TryCreateAsync(request, state))!;
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Host.FileOperationStore.RequestPause(request.Id);
        Task move = plan.MoveAsync(state, publishState: snapshot =>
        {
            if (snapshot.Status == Host.FileOperationStatus.Paused) paused.TrySetResult();
        });
        await paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(File.Exists(source));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Destination));
        if (cancel)
        {
            Host.FileOperationStore.RequestCancellation(request.Id);
            await Assert.ThrowsAsync<OperationCanceledException>(() => move.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(File.Exists(source));
        }
        else
        {
            Host.FileOperationStore.RequestResume(request.Id);
            await move.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
            Assert.False(File.Exists(source));
        }
    }

    [Fact]
    public async Task CancelledPlanningDoesNotStartAMoveAsync()
    {
        string source = NewFile("cancelled.txt");
        var request = Request([source]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Host.FastLocalMove.TryCreateAsync(request, State(request), cancellation.Token));
        Assert.True(File.Exists(source));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Destination));
    }

    [Fact]
    public void ExistingSettingsAndRequestsKeepShellMovesUntilOptedIn()
    {
        Assert.False(JsonSerializer.Deserialize<AppSettings>("{}")!.UseFastLocalMove);
        Assert.False(JsonSerializer.Deserialize<Host.FileOperationRequest>("{}")!.UseFastLocalMove);
        var settings = new AppSettings { UseFastLocalMove = true };
        Assert.True(JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!.UseFastLocalMove);
    }

    [Fact]
    public async Task RenameMerge_MovesContentsAndRemovesOnlyTheEmptyOriginalAsync()
    {
        string original = Directory.CreateDirectory(Path.Combine(_root, "original-folder")).FullName;
        string file = Path.Combine(original, "payload.txt");
        string child = Directory.CreateDirectory(Path.Combine(original, "nested")).FullName;
        await File.WriteAllTextAsync(file, "moved contents");
        await File.WriteAllTextAsync(Path.Combine(child, "nested.txt"), "nested contents");
        await File.WriteAllTextAsync(Path.Combine(Destination, "existing.txt"), "keep existing");
        Host.FileOperationRequest request = Request([file, child]);
        request.MergeSourceDirectory = original;
        Host.FileOperationState state = State(request);
        Host.FastLocalMove? plan = await Host.FastLocalMove.TryCreateAsync(request, state, publishState: static _ => { });
        Assert.NotNull(plan);
        await plan.MoveAsync(state, publishState: static _ => { });
        Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        Assert.Null(state.Warning);
        Assert.False(Directory.Exists(original));
        Assert.Equal("keep existing", await File.ReadAllTextAsync(Path.Combine(Destination, "existing.txt")));
        Assert.Equal("moved contents", await File.ReadAllTextAsync(Path.Combine(Destination, "payload.txt")));
        Assert.Equal("nested contents", await File.ReadAllTextAsync(Path.Combine(Destination, "nested", "nested.txt")));
    }

    private string NewFile(string name)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, "payload");
        return path;
    }
    private Host.FileOperationRequest Request(string[] sources) => new()
    {
        Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Move, UseFastLocalMove = true,
        Sources = sources, Destination = Destination, CreatedUtc = DateTime.UtcNow,
    };
    private static Host.FileOperationState State(Host.FileOperationRequest request) => new()
    {
        Id = request.Id, Kind = request.Kind, Status = Host.FileOperationStatus.Running,
        CreatedUtc = request.CreatedUtc,
    };
    private async Task CreateJunctionAsync(string link, string target)
    {
        Assert.StartsWith(_root + Path.DirectorySeparatorChar, Path.GetFullPath(link), StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(_root + Path.DirectorySeparatorChar, Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase);
        using Process process = Process.Start(new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("ComSpec")!,
            Arguments = $"/d /c mklink /J \"{link}\" \"{target}\"",
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
        })!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
    }
    public void Dispose()
    {
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, _previousStore);
        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
            Path.GetDirectoryName(Path.GetFullPath(_root)), ignoreCase: true);
        Assert.StartsWith("MultiExplorer.FastMove.Tests.", Path.GetFileName(_root));
        Directory.Delete(_root, recursive: true);
    }
}
