extern alias OperationHost;
using System.Runtime.InteropServices;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class SameFolderCopyNamingTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CopyIntoTheSourceFolder_CreatesNumberedCopyNames(bool useFastLocalCopy)
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "MultiExplorer.SameFolderCopy.Tests", Guid.NewGuid().ToString("N"))).FullName;
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
            string folder = Directory.CreateDirectory(Path.Combine(root, "temp")).FullName;
            string file = Path.Combine(folder, "file.txt");
            await File.WriteAllTextAsync(file, "original");
            string readme = Path.Combine(folder, "README");
            await File.WriteAllTextAsync(readme, "readme");
            string child = Directory.CreateDirectory(Path.Combine(folder, "photos")).FullName;
            await File.WriteAllTextAsync(Path.Combine(child, "a.jpg"), "a");

            Host.FileOperationState first = await CopyAsync([file, readme, child], folder, useFastLocalCopy);
            Assert.True(first.Status == Host.FileOperationStatus.Completed, $"{first.Status}: {first.FailureStage}: {first.Error}");
            Host.FileOperationState second = await CopyAsync([file], folder, useFastLocalCopy);
            Assert.True(second.Status == Host.FileOperationStatus.Completed, $"{second.Status}: {second.FailureStage}: {second.Error}");

            string[] names = Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase).ToArray()!;
            Assert.Equal(["file-copy-1.txt", "file-copy-2.txt", "file.txt", "photos", "photos-copy-1", "README", "README-copy-1"], names);
            Assert.Equal("original", await File.ReadAllTextAsync(file));
            Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(folder, "file-copy-1.txt")));
            Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(folder, "file-copy-2.txt")));
            Assert.Equal("readme", await File.ReadAllTextAsync(Path.Combine(folder, "README-copy-1")));
            Assert.Equal("a", await File.ReadAllTextAsync(Path.Combine(folder, "photos-copy-1", "a.jpg")));
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task CopyToAnotherFolder_KeepsOriginalNames()
    {
        string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
            "MultiExplorer.SameFolderCopy.Tests", Guid.NewGuid().ToString("N"))).FullName;
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
            string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
            string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
            string file = Path.Combine(source, "file.txt");
            await File.WriteAllTextAsync(file, "original");

            Host.FileOperationState state = await CopyAsync([file], destination, useFastLocalCopy: true);
            Assert.True(state.Status == Host.FileOperationStatus.Completed, $"{state.Status}: {state.FailureStage}: {state.Error}");
            Assert.Equal(["file.txt"], Directory.GetFileSystemEntries(destination).Select(Path.GetFileName).ToArray());
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            Directory.Delete(root, true);
        }
    }

    /// <summary>Runs the same preflight and engine selection as FileOperationRunner.</summary>
    private static async Task<Host.FileOperationState> CopyAsync(string[] sources, string destination, bool useFastLocalCopy)
    {
        var request = new Host.FileOperationRequest
        {
            Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy, Sources = sources,
            Destination = destination, UseFastLocalCopy = useFastLocalCopy, CreatedUtc = DateTime.UtcNow,
        };
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.Equal(0, plan.Conflicts);
        if (Host.FastFileOperation.CanExecute(request, plan))
        {
            var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
            await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state);
            return state;
        }
        var completion = new TaskCompletionSource<Host.FileOperationState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            int result = OleInitialize(IntPtr.Zero);
            try
            {
                Marshal.ThrowExceptionForHR(result);
                completion.SetResult(Host.ShellFileOperation.Execute(request, showNativeProgressDialog: false,
                    copyPlan: plan, conflictChoice: Host.CopyConflictChoice.Ask));
            }
            catch (Exception ex) { completion.SetException(ex); }
            finally { if (result >= 0) OleUninitialize(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        // A Windows prompt would wait forever for input. Fail instead of hanging.
        thread.IsBackground = true;
        thread.Start();
        return await completion.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }

    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern void OleUninitialize();
}
