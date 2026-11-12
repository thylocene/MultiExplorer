using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class ArchiveDragDropTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public async Task MultipleSelection_RoundTripsThroughNativeOleDataWithoutExtracting()
    {
        await WithArchiveAsync(async (root, archive) =>
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var source = new ArchiveBrowserControl(archive);
                form.Controls.Add(source);
                await source.LoadArchiveAsync();
                Select(source, "one.txt", "two.txt");
                ArchiveDragSelection selection = Assert.IsType<ArchiveDragSelection>(source.CaptureDragSelection());
                Assert.Equal(new[] { "one.txt", "two.txt" }, selection.Entries.Order());
                DataObject data = ArchiveDragData.Create(selection);
                Assert.False(data.GetDataPresent(DataFormats.FileDrop));
                ArchiveDragSelection read = Assert.IsType<ArchiveDragSelection>(ArchiveDragData.ReadNative(data));
                Assert.Equal(selection.SourceId, read.SourceId);
                Assert.Equal(selection.Entries, read.Entries);
                Assert.Equal(archive, read.ArchivePath);
                Assert.Equal(new[] { "source.zip" }, Directory.GetFiles(root).Select(Path.GetFileName));
            }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Drop_ExtractsOnlySelectedEntriesRelativeToTheOpenArchiveFolder(bool nested)
    {
        await WithArchiveAsync(async (root, archive) =>
        {
            byte[] before = SHA256.HashData(await File.ReadAllBytesAsync(archive));
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var source = new ArchiveBrowserControl(archive);
                form.Controls.Add(source);
                await source.LoadArchiveAsync();
                if (nested) Assert.True(source.TryNavigateDisplayPath(archive + "\\nested"));
                Select(source, nested ? ["a.txt", "sub"] : ["one.txt", "two.txt"]);
                string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
                var selection = source.CaptureDragSelection()!;
                await source.ExtractDropAsync(new(selection, destination));
                if (nested)
                {
                    Assert.Equal("nested-a", await File.ReadAllTextAsync(Path.Combine(destination, "a.txt")));
                    Assert.Equal("nested-b", await File.ReadAllTextAsync(Path.Combine(destination, "sub", "b.txt")));
                    Assert.False(Directory.Exists(Path.Combine(destination, "nested")));
                }
                else
                {
                    Assert.Equal("first", await File.ReadAllTextAsync(Path.Combine(destination, "one.txt")));
                    Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(destination, "two.txt")));
                    Assert.False(Directory.Exists(Path.Combine(destination, "nested")));
                }
                Assert.False(source.IsBusy);
                Assert.Equal(2, source.SelectionCount);
            });
            Assert.Equal(before, SHA256.HashData(await File.ReadAllBytesAsync(archive)));
        });
    }

    [Theory]
    [InlineData(DialogResult.Yes)]
    [InlineData(DialogResult.No)]
    [InlineData(DialogResult.Cancel)]
    public async Task MultipleExistingFiles_AskOnceAndRespectTheDecision(DialogResult choice)
    {
        await WithArchiveAsync(async (root, archive) =>
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                int prompts = 0;
                using var source = new ArchiveBrowserControl(archive, (count, _) =>
                {
                    Assert.Equal(2, count);
                    prompts++;
                    return choice;
                });
                form.Controls.Add(source);
                await source.LoadArchiveAsync();
                Select(source, "one.txt", "two.txt");
                string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
                foreach (string name in new[] { "one.txt", "two.txt" })
                    await File.WriteAllTextAsync(Path.Combine(destination, name), "keep");
                await source.ExtractDropAsync(new(source.CaptureDragSelection()!, destination));
                Assert.Equal(1, prompts);
                Assert.Equal(choice == DialogResult.Yes ? "first" : "keep",
                    await File.ReadAllTextAsync(Path.Combine(destination, "one.txt")));
                Assert.Equal(choice == DialogResult.Yes ? "second" : "keep",
                    await File.ReadAllTextAsync(Path.Combine(destination, "two.txt")));
            }));
    }

    [Fact]
    public async Task NativeTarget_AcceptsAnArchiveSelectionAndAlwaysCopies()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(form =>
        {
            var selection = new ArchiveDragSelection(Guid.NewGuid(), @"C:\source.zip", "", ["one.txt", "two.txt"]);
            DataObject data = ArchiveDragData.Create(selection);
            ArchiveDropEventArgs? request = null;
            var target = new ShellFileDropTarget(_ => @"C:\destination", (_, _, _) => throw new InvalidOperationException(),
                archiveDrop: value => request = value);
            uint effect = NativeMethods.DROPEFFECT_COPY;
            target.DragEnter(data, NativeMethods.MK_SHIFT, default, ref effect);
            Assert.Equal(NativeMethods.DROPEFFECT_COPY, effect);
            target.DragOver(NativeMethods.MK_SHIFT, default, ref effect);
            target.Drop(data, NativeMethods.MK_SHIFT, default, ref effect);
            Assert.Equal(NativeMethods.DROPEFFECT_COPY, effect);
            Assert.NotNull(request);
            Assert.Equal(selection.SourceId, request.Selection.SourceId);
            Assert.Equal(@"C:\destination", request.Destination);
            return Task.CompletedTask;
        });
    }

    internal static void Select(ArchiveBrowserControl view, params string[] names)
    {
        var list = (ListView)view.Controls.Find("lvEntries", true).Single();
        list.SelectedIndices.Clear();
        for (int index = 0; index < list.VirtualListSize; index++)
            if (names.Contains(list.Items[index].Text)) list.Items[index].Selected = true;
        Assert.Equal(names.Length, list.SelectedIndices.Count);
    }

    internal static async Task WithArchiveAsync(Func<string, string, Task> action)
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.ArchiveDrag.");
        string path = Path.Combine(root.FullName, "source.zip");
        try
        {
            using (ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach ((string name, string content) in new[]
                    { ("one.txt", "first"), ("two.txt", "second"), ("nested/a.txt", "nested-a"), ("nested/sub/b.txt", "nested-b") })
                {
                    await using Stream stream = archive.CreateEntry(name).Open();
                    await using var writer = new StreamWriter(stream);
                    await writer.WriteAsync(content);
                }
            }
            await action(root.FullName, path);
        }
        finally { root.Delete(recursive: true); }
    }
}
