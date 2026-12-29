extern alias OperationHost;
using System.Runtime.InteropServices;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class ReviewedCopyExecutionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task KeepBoth_TypeConflictsCopySubtreesUnderNumberedNamesAsync(int engine)
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "MultiExplorer.ReviewedCopy.Tests", Guid.NewGuid().ToString("N"))).FullName;
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
            Directory.CreateDirectory(Path.Combine(source, "archive.v1", "empty"));
            Directory.CreateDirectory(Path.Combine(destination, "blocked"));
            await File.WriteAllTextAsync(Path.Combine(source, "archive.v1", "child.txt"), "child");
            await File.WriteAllTextAsync(Path.Combine(source, "blocked"), "source file");
            await File.WriteAllTextAsync(Path.Combine(destination, "archive.v1"), "original file");
            await File.WriteAllTextAsync(Path.Combine(destination, "blocked", "original.txt"), "original child");
            var request = new Host.FileOperationRequest
            {
                Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy,
                Sources = Directory.GetFileSystemEntries(source), Destination = destination, CreatedUtc = DateTime.UtcNow,
            };
            Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
            Assert.Equal(2, plan.ConflictItems.Count);
            var selection = new Host.CopyConflictSelection(plan);
            selection.SelectAll(true, true);
            selection.SelectAll(false, true);
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
            Host.FileOperationState state = await ExecuteAsync(request, selection.CreatePlan(), engine);
            Assert.True(state.Status == Host.FileOperationStatus.Completed, $"{state.Status}: {state.FailureStage}: {state.Error}");
            Assert.Equal("original file", await File.ReadAllTextAsync(Path.Combine(destination, "archive.v1")));
            Assert.Equal("original child", await File.ReadAllTextAsync(Path.Combine(destination, "blocked", "original.txt")));
            Assert.Equal("source file", await File.ReadAllTextAsync(Path.Combine(destination, "blocked (2)")));
            Assert.Equal("child", await File.ReadAllTextAsync(Path.Combine(destination, "archive.v1 (2)", "child.txt")));
            Assert.True(Directory.Exists(Path.Combine(destination, "archive.v1 (2)", "empty")));
            Assert.Equal(4, state.CompletedItems);
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MixedChoices_CopyOnlySelectedVersionsAndPreserveNumberedFilesAsync(int engine)
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "MultiExplorer.ReviewedCopy.Tests", Guid.NewGuid().ToString("N"))).FullName;
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        try
        {
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
            Directory.CreateDirectory(Path.Combine(source, "nested"));
            Directory.CreateDirectory(Path.Combine(destination, "nested"));
            Directory.CreateDirectory(Path.Combine(source, "new", "empty"));
            foreach (string name in new[] { "replace.txt", "skip.txt", "both.txt", "neither.txt", "same.txt", @"nested\both.txt" })
            {
                await File.WriteAllTextAsync(Path.Combine(source, name), "source " + name);
                await File.WriteAllTextAsync(Path.Combine(destination, name), "target " + name);
                File.SetLastWriteTimeUtc(Path.Combine(source, name), new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
                File.SetLastWriteTimeUtc(Path.Combine(destination, name), new DateTime(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc));
            }
            await File.WriteAllTextAsync(Path.Combine(source, "new", "child.txt"), "new child");
            await File.WriteAllTextAsync(Path.Combine(destination, "both (2).txt"), "existing numbered copy");
            await File.WriteAllTextAsync(Path.Combine(source, "same.txt"), "identical");
            File.Copy(Path.Combine(source, "same.txt"), Path.Combine(destination, "same.txt"), true);
            var request = new Host.FileOperationRequest
            {
                Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy,
                Sources = Directory.GetFileSystemEntries(source), Destination = destination, CreatedUtc = DateTime.UtcNow,
            };
            Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
            Assert.Equal(6, plan.ConflictItems.Count);
            Assert.Single(plan.ConflictItems.Where(item => item.SameDateAndSize));
            var selection = new Host.CopyConflictSelection(plan) { SkipMatching = true };
            for (int row = 0; row < selection.Items.Count; row++)
            {
                string name = Path.GetFileName(selection.Items[row].Source.FullPath);
                selection.Select(row, true, name is "replace.txt" or "both.txt" or "same.txt");
                selection.Select(row, false, name is "skip.txt" or "both.txt");
            }
            Host.CopyPlan reviewed = selection.CreatePlan();
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
            Host.FileOperationState state = await ExecuteAsync(request, reviewed, engine);
            Assert.True(state.Status == Host.FileOperationStatus.Completed, $"{state.Status}: {state.FailureStage}: {state.Error}");
            Assert.Equal("source replace.txt", await File.ReadAllTextAsync(Path.Combine(destination, "replace.txt")));
            Assert.Equal("target skip.txt", await File.ReadAllTextAsync(Path.Combine(destination, "skip.txt")));
            Assert.Equal("target neither.txt", await File.ReadAllTextAsync(Path.Combine(destination, "neither.txt")));
            Assert.Equal("target both.txt", await File.ReadAllTextAsync(Path.Combine(destination, "both.txt")));
            Assert.Equal("existing numbered copy", await File.ReadAllTextAsync(Path.Combine(destination, "both (2).txt")));
            Assert.Equal("source both.txt", await File.ReadAllTextAsync(Path.Combine(destination, "both (3).txt")));
            Assert.Equal(@"target nested\both.txt", await File.ReadAllTextAsync(Path.Combine(destination, "nested", "both.txt")));
            Assert.Equal(@"source nested\both.txt", await File.ReadAllTextAsync(Path.Combine(destination, "nested", "both (2).txt")));
            Assert.Equal("identical", await File.ReadAllTextAsync(Path.Combine(destination, "same.txt")));
            Assert.Single(Directory.GetFiles(destination, "same*"));
            Assert.True(Directory.Exists(Path.Combine(destination, "new", "empty")));
            Assert.Equal("new child", await File.ReadAllTextAsync(Path.Combine(destination, "new", "child.txt")));
            Assert.Equal(reviewed.GetMetrics(Host.CopyConflictChoice.ChoosePerFile).ItemCount, state.CompletedItems);
            Assert.Equal(state.TotalBytes, state.BytesCompleted);
            Assert.Equal(state.TotalWork, state.WorkCompleted);
            Assert.Equal("source replace.txt", await File.ReadAllTextAsync(Path.Combine(source, "replace.txt")));
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            Directory.Delete(root, true);
        }
    }

    private static async Task<Host.FileOperationState> ExecuteAsync(Host.FileOperationRequest request, Host.CopyPlan plan, int engine)
    {
        if (engine == 2)
        {
            var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
            await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.ChoosePerFile, state);
            return state;
        }
        var completion = new TaskCompletionSource<Host.FileOperationState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            int result = OleInitialize(IntPtr.Zero);
            try
            {
                Marshal.ThrowExceptionForHR(result);
                if (engine == 1)
                {
                    // Exercise the WSL copy engine against an isolated local tree.
                    // This verifies decisions without requiring a WSL distribution.
                    Host.FileOperationSourceMetrics metrics = plan.GetMetrics(Host.CopyConflictChoice.ChoosePerFile);
                    var state = new Host.FileOperationState
                    {
                        Id = request.Id, Kind = request.Kind, TotalItems = metrics.ItemCount,
                        TotalBytes = metrics.TotalBytes, ItemCountIsComplete = metrics.IsComplete,
                    };
                    var sink = new Host.ShellFileOperation.FileOperationProgressSink(state, new(request.Id));
                    Host.WslFileOperation.Copy(request, state, sink, plan, Host.CopyConflictChoice.ChoosePerFile);
                    state.Status = Host.FileOperationStatus.Completed;
                    completion.SetResult(state);
                }
                else completion.SetResult(Host.ShellFileOperation.Execute(request, showNativeProgressDialog: false,
                    copyPlan: plan, conflictChoice: Host.CopyConflictChoice.ChoosePerFile));
            }
            catch (Exception ex) { completion.SetException(ex); }
            finally { if (result >= 0) OleUninitialize(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return await completion.Task;
    }

    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
}
