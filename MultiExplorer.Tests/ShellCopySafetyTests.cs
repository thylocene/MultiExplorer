extern alias OperationHost;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Host = OperationHost::MultiExplorer;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class ShellCopySafetyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MultiExplorer.ShellCopySafety.").FullName;
    private readonly string? _previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);

    public ShellCopySafetyTests() => Environment.SetEnvironmentVariable(
        FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(_root, "operations"));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationDuringShellTransferKeepsExistingFileAndStreams(bool nested)
    {
        string sourceDirectory = Folder("source"), destination = Folder("destination");
        await NtfsCompressionTests.CompressAsync(sourceDirectory);
        string source = Path.Combine(sourceDirectory, "large.bin");
        await WriteLargeFileAsync(source);
        string targetDirectory = nested ? Directory.CreateDirectory(Path.Combine(destination, "source")).FullName : destination;
        string target = Path.Combine(targetDirectory, "large.bin");
        await File.WriteAllTextAsync(target, "original destination");
        await File.WriteAllTextAsync(target + ":original", "original stream");
        Host.FileOperationRequest request = Request([nested ? sourceDirectory : source], destination);
        var item = new Host.CopyCandidate(nested ? sourceDirectory : source, destination)
        {
            ItemCount = nested ? 2 : 1, Bytes = new FileInfo(source).Length,
            IsDirectory = nested, ReplaceExisting = true,
        };
        var batch = new Host.ShellCopyBatch(request, [item],
            new Dictionary<Host.CopyCandidate, string> { [item] = nested ? "source" : "large.bin" });
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task<Host.FileOperationState> copy = batch.ExecuteAsync(_ => { }, cancellation.Token);
        await UntilStagingHasPayloadAsync(destination, copy, cancellation.Token);
        Assert.Equal("original destination", await File.ReadAllTextAsync(target));
        cancellation.Cancel();
        try
        {
            Host.FileOperationState state = await copy.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(Host.FileOperationStatus.Cancelled, state.Status);
        }
        catch (OperationCanceledException error) { Assert.True(error.CancellationToken.IsCancellationRequested || cancellation.IsCancellationRequested); }
        Assert.Equal("original destination", await File.ReadAllTextAsync(target));
        Assert.Equal("original stream", await File.ReadAllTextAsync(target + ":original"));
        AssertNoStaging(destination);
    }

    [Fact]
    public async Task NativeMetadataFailureCannotDeleteConcurrentShellReplacement()
    {
        string compressed = Folder("compressed"), ordinary = Folder("ordinary"), destination = Folder("destination");
        await NtfsCompressionTests.CompressAsync(compressed);
        string source = Path.Combine(compressed, "large.bin"), target = Path.Combine(destination, "large.bin");
        await WriteLargeFileAsync(source);
        await File.WriteAllTextAsync(Path.Combine(ordinary, "child.txt"), "ordinary payload");
        await File.WriteAllTextAsync(target, "original destination");
        await File.WriteAllTextAsync(target + ":original", "original stream");
        Host.FileOperationRequest request = Request([source, ordinary], destination);
        Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
        Assert.True(Host.FastFileOperation.CanExecute(request, plan));
        var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
        var failMetadata = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task copy = Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Replace, state,
            timeout.Token, _ => { }, async (_, token) =>
            {
                await failMetadata.Task.WaitAsync(token);
                throw new IOException("Simulated native metadata failure.");
            });
        await UntilStagingHasPayloadAsync(destination, copy, timeout.Token);
        Assert.Equal("original destination", await File.ReadAllTextAsync(target));
        failMetadata.TrySetResult();
        IOException error = await Assert.ThrowsAsync<IOException>(() => copy.WaitAsync(timeout.Token));
        Assert.Contains("Simulated native metadata failure", error.Message);
        Assert.Equal("original destination", await File.ReadAllTextAsync(target));
        Assert.Equal("original stream", await File.ReadAllTextAsync(target + ":original"));
        Assert.NotEqual(Host.FileOperationStatus.Completed, state.Status);
        AssertNoStaging(destination);
    }

    [Theory]
    [InlineData(false, false, false)] [InlineData(false, false, true)]
    [InlineData(false, true, false)] [InlineData(false, true, true)]
    [InlineData(true, false, false)] [InlineData(true, false, true)]
    [InlineData(true, true, false)] [InlineData(true, true, true)]
    public async Task SuccessfulShellReplacementPreservesCompressionPermissionsAndIndependentOldHardLinks(
        bool compressedParent, bool readOnlyTarget, bool readOnlySource)
    {
        string sourceDirectory = Folder("source"), destination = Folder("destination");
        await NtfsCompressionTests.CompressAsync(sourceDirectory);
        string source = Path.Combine(sourceDirectory, "same.txt"), target = Path.Combine(destination, "same.txt");
        await File.WriteAllTextAsync(source, new string('x', 131072));
        await File.WriteAllTextAsync(source + ":source", "source stream");
        DateTime modified = new(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, modified);
        if (readOnlySource) File.SetAttributes(source, File.GetAttributes(source) | FileAttributes.ReadOnly);
        if (compressedParent) await NtfsCompressionTests.CompressAsync(destination);
        await File.WriteAllTextAsync(target, "old destination");
        await NtfsCompressionTests.SetCompressionAsync(target, !compressedParent);
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var security = new FileSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        new FileInfo(target).SetAccessControl(security);
        string expectedDacl = new FileInfo(target).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        string oldLink = Path.Combine(_root, "old-hard-link.txt");
        if (readOnlyTarget)
        {
            File.SetAttributes(target, File.GetAttributes(target) | FileAttributes.ReadOnly);
            Assert.True(CreateHardLinkW(oldLink, target, 0));
        }
        Host.FileOperationRequest request = Request([source], destination);
        var item = new Host.CopyCandidate(source, destination)
        {
            ItemCount = 1, Bytes = new FileInfo(source).Length, ReplaceExisting = true,
        };
        var batch = new Host.ShellCopyBatch(request, [item], new Dictionary<Host.CopyCandidate, string> { [item] = "same.txt" });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Host.FileOperationState result = await batch.ExecuteAsync(_ => { }, timeout.Token);
        Assert.Equal(Host.FileOperationStatus.Completed, result.Status);
        Assert.Equal(await File.ReadAllTextAsync(source), await File.ReadAllTextAsync(target));
        Assert.Equal("source stream", await File.ReadAllTextAsync(target + ":source"));
        Assert.Equal(!compressedParent, (File.GetAttributes(target) & FileAttributes.Compressed) != 0);
        Assert.Equal(readOnlySource, (File.GetAttributes(target) & FileAttributes.ReadOnly) != 0);
        Assert.Equal(expectedDacl, new FileInfo(target).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(target));
        if (readOnlyTarget)
        {
            Assert.Equal("old destination", await File.ReadAllTextAsync(oldLink));
            Assert.True((File.GetAttributes(oldLink) & FileAttributes.ReadOnly) != 0);
        }
        AssertNoStaging(destination);
        Assert.Empty(Directory.GetFiles(destination, "*.recovery"));
    }

    [Fact]
    public async Task StagingDoesNotLengthenAnAlreadyLongFileExtension()
    {
        string source = Folder("source"), destination = Folder("destination");
        string name = "file." + new string('x', 240);
        var item = new Host.CopyCandidate(Path.Combine(source, name), destination) { ItemCount = 1, Bytes = 7 };
        using var staging = Host.ShellCopyStaging.Create([item],
            new Dictionary<Host.CopyCandidate, string> { [item] = name }, default);
        Host.CopyCandidate copy = Assert.Single(staging.Copies);
        string staged = Path.Combine(copy.Destination, staging.Names[copy]);
        await File.WriteAllTextAsync(staged, "payload");
        staging.Commit(new(Guid.NewGuid()), default);
        Assert.Equal("payload", await File.ReadAllTextAsync(Path.Combine(destination, name)));
    }

    [Fact]
    public async Task KeepBothDirectoryCannotMergeWithANewArrivalAtItsReservedName()
    {
        string source = Folder("source"), destination = Folder("destination");
        var item = new Host.CopyCandidate(source, destination) { ItemCount = 1, IsDirectory = true, KeepBoth = true };
        using var staging = Host.ShellCopyStaging.Create([item],
            new Dictionary<Host.CopyCandidate, string> { [item] = "source (2)" }, default);
        Host.CopyCandidate copy = Assert.Single(staging.Copies);
        string staged = Directory.CreateDirectory(Path.Combine(copy.Destination, staging.Names[copy])).FullName;
        await File.WriteAllTextAsync(Path.Combine(staged, "ours.txt"), "staged copy");
        string arrival = Directory.CreateDirectory(Path.Combine(destination, "source (2)")).FullName;
        await File.WriteAllTextAsync(Path.Combine(arrival, "theirs.txt"), "new arrival");
        Assert.Throws<IOException>(() => staging.Commit(new(Guid.NewGuid()), default));
        Assert.Equal("new arrival", await File.ReadAllTextAsync(Path.Combine(arrival, "theirs.txt")));
        Assert.False(File.Exists(Path.Combine(arrival, "ours.txt")));
    }

    [Fact]
    public async Task CommitFailureRetainsOldDataOutsideStagingCleanup()
    {
        string sourceDirectory = Folder("source"), destination = Folder("destination");
        await NtfsCompressionTests.CompressAsync(sourceDirectory);
        string source = Path.Combine(sourceDirectory, "same.txt"), target = Path.Combine(destination, "same.txt");
        await File.WriteAllTextAsync(source, "replacement");
        await File.WriteAllTextAsync(target, "old destination");
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var denied = new FileSystemAccessRule(identity.User!, FileSystemRights.WriteAttributes, AccessControlType.Deny);
        FileSecurity security = new FileInfo(target).GetAccessControl();
        security.AddAccessRule(denied);
        new FileInfo(target).SetAccessControl(security);
        try
        {
            Host.FileOperationRequest request = Request([source], destination);
            var item = new Host.CopyCandidate(source, destination) { ItemCount = 1, Bytes = 11, ReplaceExisting = true };
            var batch = new Host.ShellCopyBatch(request, [item], new Dictionary<Host.CopyCandidate, string> { [item] = "same.txt" });
            IOException error = await Assert.ThrowsAsync<IOException>(() => batch.ExecuteAsync(_ => { }, default));
            string recovery = Assert.Single(Directory.GetFiles(destination, "*.recovery"));
            Assert.Contains(recovery, error.Message);
            Assert.Equal("old destination", await File.ReadAllTextAsync(recovery));
            AssertNoStaging(destination);
        }
        finally
        {
            foreach (string path in Directory.GetFiles(destination))
            {
                FileSecurity current = new FileInfo(path).GetAccessControl();
                current.RemoveAccessRuleSpecific(denied);
                new FileInfo(path).SetAccessControl(current);
            }
        }
    }

    [Fact]
    public Task FastPipelineForwardsTheCapturedOwnerHandleToItsShellBatch() =>
        PanelInitialLoadingTests.RunOnStaAsync(async form =>
        {
            string sourceDirectory = Folder("source"), destination = Folder("destination");
            string special = Path.Combine(sourceDirectory, "special.txt");
            await File.WriteAllTextAsync(special, "special");
            await NtfsCompressionTests.CompressAsync(special);
            string ordinary = Path.Combine(sourceDirectory, "ordinary.txt");
            await File.WriteAllTextAsync(ordinary, "ordinary");
            Host.FileOperationRequest request = Request([special, ordinary], destination);
            Host.CopyPlan plan = await Host.CopyPreflight.ScanAsync(request, _ => { }, default);
            var state = new Host.FileOperationState { Id = request.Id, Kind = request.Kind };
            nint owner = form.Handle;
            bool forwarded = false;
            await Host.FastFileOperation.CopyAsync(request, plan, Host.CopyConflictChoice.Ask, state,
                publishState: _ => { }, ownerWindow: owner, copyShellBatchAsync: async (batch, publish, token) =>
                {
                    Assert.Equal(owner, batch.OwnerWindow);
                    forwarded = true;
                    return await batch.ExecuteAsync(publish, token);
                });
            Assert.True(forwarded);
            Assert.Equal(Host.FileOperationStatus.Completed, state.Status);
        });

    private static async Task UntilStagingHasPayloadAsync(string destination, Task operation, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            foreach (string root in Directory.GetDirectories(destination, ".multiexplorer-shell-*"))
                if (Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                    .Any(path => new FileInfo(path).Length > 1024 * 1024)) return;
            Assert.False(operation.IsCompleted, "The copy finished before the cancellation/failure could be exercised.");
            await Task.Delay(1, token);
        }
    }

    private static async Task WriteLargeFileAsync(string path)
    {
        byte[] block = new byte[1024 * 1024];
        new Random(729).NextBytes(block);
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            block.Length, FileOptions.Asynchronous);
        for (int index = 0; index < 512; index++) await stream.WriteAsync(block);
    }

    private static void AssertNoStaging(string destination) =>
        Assert.Empty(Directory.GetDirectories(destination, ".multiexplorer-shell-*"));

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
    private static Host.FileOperationRequest Request(string[] sources, string destination) => new()
    {
        Id = Guid.NewGuid(), Kind = Host.FileOperationKind.Copy, Sources = sources,
        Destination = destination, UseFastLocalCopy = true, CreatedUtc = DateTime.UtcNow,
    };

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, _previousStore);
        string temporary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        Assert.StartsWith(temporary + Path.DirectorySeparatorChar, Path.GetFullPath(_root), StringComparison.OrdinalIgnoreCase);
        foreach (string path in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        Directory.Delete(_root, recursive: true);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string name, string existing, nint security);
}
