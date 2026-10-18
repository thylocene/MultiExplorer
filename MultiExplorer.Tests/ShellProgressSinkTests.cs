extern alias OperationHost;
using Host = OperationHost::MultiExplorer;
using Shell = OperationHost::MultiExplorer.ShellFileOperation;

namespace MultiExplorer.Tests;

public sealed class ShellProgressSinkTests
{
    [Fact]
    public void ProgressImmediatelyBeforeEveryFile_DoesNotStarveFilenameUpdates()
    {
        long now = 1_000;
        var state = new Host.FileOperationState { Id = Guid.NewGuid() };
        var publishedNames = new List<string?>();
        var sink = new Shell.FileOperationProgressSink(state, new(state.Id),
            () => now, snapshot => publishedNames.Add(snapshot.CurrentItem));
        var item = new TestShellItem("first.txt");
        sink.StartOperations();

        for (uint index = 0; index < 100; index++)
        {
            now += 150;
            item.Name = $"file-{index}.txt";
            sink.UpdateProgress(100, index);
            Assert.Equal(0, sink.PreCopyItem(0, item, item, null));
            Assert.Equal(item.Name, state.CurrentItem);
        }

        now += 150;
        sink.UpdateProgress(100, 100);
        Assert.Equal("file-99.txt", publishedNames[^1]);
        // The name fix must not double disk writes for each progress interval.
        Assert.Equal(102, publishedNames.Count);
    }

    [Fact]
    public void RapidFileCallbacks_ThrottleNameResolutionAndStateWritesIndependently()
    {
        long now = 1_000;
        int writes = 0;
        var state = new Host.FileOperationState { Id = Guid.NewGuid() };
        var sink = new Shell.FileOperationProgressSink(state, new(state.Id),
            () => now, _ => writes++);
        var item = new TestShellItem("file.txt");
        for (int index = 0; index < 1_000; index++)
        {
            sink.UpdateProgress(1_000, (uint)index);
            sink.PreCopyItem(0, item, item, null);
            now++;
        }
        Assert.Equal(7, item.NameLookups);
        Assert.Equal(7, writes);
    }

    [Fact]
    public void FailedNameLookup_PreservesLastKnownFilename()
    {
        long now = 1_000;
        var state = new Host.FileOperationState { Id = Guid.NewGuid() };
        var sink = new Shell.FileOperationProgressSink(state, new(state.Id),
            () => now, _ => { });
        var item = new TestShellItem("known.txt");
        sink.PreCopyItem(0, item, item, null);
        now += 150;
        item.Name = string.Empty;
        item.NameResult = unchecked((int)0x80004005);
        sink.PreCopyItem(0, item, item, null);
        Assert.Equal("known.txt", state.CurrentItem);
    }

    private sealed class TestShellItem(string name) : Shell.IShellItem
    {
        internal string Name { get; set; } = name;
        internal int NameLookups { get; private set; }
        internal int NameResult { get; set; }

        public int GetDisplayName(uint sigdnName, out string displayName)
        {
            NameLookups++;
            displayName = Name;
            return NameResult;
        }

        public int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv)
            => throw new NotSupportedException();
        public int GetParent(out Shell.IShellItem parent) => throw new NotSupportedException();
        public int GetAttributes(uint mask, out uint attributes) => throw new NotSupportedException();
        public int Compare(Shell.IShellItem other, uint hint, out int order) => throw new NotSupportedException();
    }
}
