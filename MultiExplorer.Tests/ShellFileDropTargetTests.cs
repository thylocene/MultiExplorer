namespace MultiExplorer.Tests;

public sealed class ShellFileDropTargetTests
{
    private static readonly string Destination =
        Path.GetPathRoot(Environment.SystemDirectory)!;

    [Fact]
    public void ChooseEffect_ControlRequestsCopy()
    {
        uint effect = ShellFileDropTarget.ChooseEffect(
            NativeMethods.DROPEFFECT_COPY | NativeMethods.DROPEFFECT_MOVE,
            NativeMethods.MK_CONTROL,
            [Path.Combine(Destination, "source.txt")],
            Destination);

        Assert.Equal(NativeMethods.DROPEFFECT_COPY, effect);
    }

    [Fact]
    public void ChooseEffect_ShiftRequestsMove()
    {
        uint effect = ShellFileDropTarget.ChooseEffect(
            NativeMethods.DROPEFFECT_COPY | NativeMethods.DROPEFFECT_MOVE,
            NativeMethods.MK_SHIFT,
            [Path.Combine(Destination, "source.txt")],
            Destination);

        Assert.Equal(NativeMethods.DROPEFFECT_MOVE, effect);
    }

    [Fact]
    public void ChooseEffect_DefaultsToMoveOnSameVolume()
    {
        uint effect = ShellFileDropTarget.ChooseEffect(
            NativeMethods.DROPEFFECT_COPY | NativeMethods.DROPEFFECT_MOVE,
            0,
            [Path.Combine(Destination, "source.txt")],
            Destination);

        Assert.Equal(NativeMethods.DROPEFFECT_MOVE, effect);
    }

    [Fact]
    public void ChooseEffect_DefaultsToMoveFromNetworkPath()
    {
        uint effect = ShellFileDropTarget.ChooseEffect(
            NativeMethods.DROPEFFECT_COPY | NativeMethods.DROPEFFECT_MOVE,
            0,
            [@"\\server\share\source.txt"],
            Destination);

        Assert.Equal(NativeMethods.DROPEFFECT_MOVE, effect);
    }

    [Fact]
    public void ChooseEffect_ControlCopiesFromNetworkPath()
    {
        uint effect = ShellFileDropTarget.ChooseEffect(
            NativeMethods.DROPEFFECT_COPY | NativeMethods.DROPEFFECT_MOVE,
            NativeMethods.MK_CONTROL,
            [@"\\server\share\source.txt"],
            Destination);

        Assert.Equal(NativeMethods.DROPEFFECT_COPY, effect);
    }

    [Fact]
    public void ChooseEffect_AllowsOpenNetworkFolderWhenDirectoryProbeFails()
    {
        const string destination = @"\\server\share\movies";
        uint effect = ShellFileDropTarget.ChooseEffect(
            NativeMethods.DROPEFFECT_COPY | NativeMethods.DROPEFFECT_MOVE,
            NativeMethods.MK_CONTROL,
            [Path.Combine(Destination, "source.txt")],
            destination,
            destinationIsOpenNetworkFolder: true);

        Assert.Equal(NativeMethods.DROPEFFECT_COPY, effect);
        Assert.Equal(NativeMethods.DROPEFFECT_NONE,
            ShellFileDropTarget.ChooseEffect(
                NativeMethods.DROPEFFECT_COPY,
                NativeMethods.MK_CONTROL,
                [Path.Combine(Destination, "source.txt")],
                string.Empty,
                destinationIsOpenNetworkFolder: true));
    }

    [Fact]
    public void ChooseEffect_RejectsRightButtonDrag()
    {
        uint effect = ShellFileDropTarget.ChooseEffect(
            NativeMethods.DROPEFFECT_COPY | NativeMethods.DROPEFFECT_MOVE,
            NativeMethods.MK_RBUTTON,
            [Path.Combine(Destination, "source.txt")],
            Destination);

        Assert.Equal(NativeMethods.DROPEFFECT_NONE, effect);
    }

    [Fact]
    public void ResolveNamedDropFolder_UsesTheFolderUnderThePointer()
    {
        string parent = Path.Combine(Path.GetTempPath(),
            $"MultiExplorer-drop-{Guid.NewGuid():N}");
        string folder1 = Path.Combine(parent, "folder1");
        string folder2 = Path.Combine(parent, "folder2");
        Directory.CreateDirectory(folder1);
        Directory.CreateDirectory(folder2);
        try
        {
            Assert.Equal(folder2,
                ExplorerHost.ResolveNamedDropFolder(parent, "folder2"));
            Assert.Null(ExplorerHost.ResolveNamedDropFolder(parent, "missing"));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Theory]
    [InlineData("folder2", "folder2", true)]
    [InlineData("folder2, File folder", "folder2", true)]
    [InlineData("folder21", "folder2", false)]
    public void AccessibleNameMatching_DistinguishesSiblingFolders(
        string accessibleName, string shellName, bool expected)
    {
        Assert.Equal(expected, ExplorerHost.MatchesAccessibleDisplayName(
            accessibleName, shellName));
    }

    [Fact]
    public void Drop_IntoTheFolderThatHoldsTheItem_StartsNoMove()
    {
        Exception? failure = null;
        var finished = new ManualResetEventSlim(false);
        string folder = Path.Combine(Path.GetTempPath(), $"MultiExplorer-drop-in-place-{Guid.NewGuid():N}");
        string other = Path.Combine(folder, "other");
        Directory.CreateDirectory(other);
        string file = Path.Combine(folder, "picture.png");
        File.WriteAllText(file, "x");
        var thread = new Thread(() =>
        {
            NativeMethods.OleInitialize(IntPtr.Zero);
            try
            {
                var started = new List<(string Destination, bool Move)>();
                string destination = folder;
                var target = new ShellFileDropTarget(_ => destination,
                    (_, to, move) => { started.Add((to, move)); return true; });
                var data = new System.Windows.Forms.DataObject();
                data.SetData(System.Windows.Forms.DataFormats.FileDrop, new[] { file });
                var comData = (System.Runtime.InteropServices.ComTypes.IDataObject)data;

                // The sequence recorded in app.log: a right-click wobble starts
                // a drag that drops in place with no button or modifier held.
                uint effect = NativeMethods.DROPEFFECT_COPY | NativeMethods.DROPEFFECT_MOVE | 4u /* DROPEFFECT_LINK */;
                Assert.Equal(0, target.DragEnter(comData, 0, default, ref effect));
                effect = NativeMethods.DROPEFFECT_COPY | NativeMethods.DROPEFFECT_MOVE | 4u /* DROPEFFECT_LINK */;
                Assert.Equal(0, target.Drop(comData, 0, default, ref effect));
                Assert.Empty(started);
                Assert.Equal(NativeMethods.DROPEFFECT_NONE, effect);

                // Dropping the same item on a different folder still moves it.
                destination = other;
                effect = NativeMethods.DROPEFFECT_COPY | NativeMethods.DROPEFFECT_MOVE;
                Assert.Equal(0, target.DragEnter(comData, 0, default, ref effect));
                Assert.Equal(0, target.Drop(comData, 0, default, ref effect));
                Assert.Equal([(other, true)], started);

                // An explicit Ctrl copy into the same folder is still allowed.
                destination = folder;
                effect = NativeMethods.DROPEFFECT_COPY | NativeMethods.DROPEFFECT_MOVE;
                Assert.Equal(0, target.DragEnter(comData, NativeMethods.MK_CONTROL, default, ref effect));
                Assert.Equal(0, target.Drop(comData, NativeMethods.MK_CONTROL, default, ref effect));
                Assert.Equal((folder, false), started[^1]);
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                NativeMethods.OleUninitialize();
                finished.Set();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            Assert.True(finished.Wait(TimeSpan.FromSeconds(5)), "OLE Drop did not return promptly.");
            thread.Join();
            if (failure != null) throw failure;
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void Drop_ExtractsMultipleCfHDropPathsAndSchedulesOperation()
    {
        Exception? failure = null;
        var finished = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            NativeMethods.OleInitialize(IntPtr.Zero);
            try
            {
                string[] expected =
                [
                    Path.Combine(Destination, "one.txt"),
                    Path.Combine(Destination, "folder"),
                ];
                string[]? actual = null;
                string? actualDestination = null;
                bool? actualMove = null;
                string hoveredDestination = Environment.SystemDirectory;

                var target = new ShellFileDropTarget(
                    point => point.x switch
                    {
                        41 => string.Empty,
                        42 => hoveredDestination,
                        _ => Destination,
                    },
                    (paths, destination, move) =>
                    {
                        actual = paths;
                        actualDestination = destination;
                        actualMove = move;
                        return true;
                    });
                var data = new System.Windows.Forms.DataObject();
                data.SetData(System.Windows.Forms.DataFormats.FileDrop, expected);
                var comData = (System.Runtime.InteropServices.ComTypes.IDataObject)data;

                uint effect = NativeMethods.DROPEFFECT_COPY | NativeMethods.DROPEFFECT_MOVE;
                Assert.Equal(0, target.DragEnter(comData, NativeMethods.MK_CONTROL, default, ref effect));
                Assert.Equal(NativeMethods.DROPEFFECT_COPY, effect);
                var invalidPoint = new NativeMethods.POINTL { x = 41, y = 7 };
                Assert.Equal(0, target.DragOver(NativeMethods.MK_CONTROL,
                    invalidPoint, ref effect));
                Assert.Equal(NativeMethods.DROPEFFECT_NONE, effect);
                var dropPoint = new NativeMethods.POINTL { x = 42, y = 7 };
                Assert.Equal(0, target.DragOver(NativeMethods.MK_CONTROL,
                    dropPoint, ref effect));
                Assert.Equal(NativeMethods.DROPEFFECT_COPY, effect);
                Assert.Equal(0, target.Drop(comData, NativeMethods.MK_CONTROL,
                    dropPoint, ref effect));

                Assert.Equal(expected, actual);
                Assert.Equal(hoveredDestination, actualDestination);
                Assert.False(actualMove);
                Assert.Equal(NativeMethods.DROPEFFECT_COPY, effect);
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                NativeMethods.OleUninitialize();
                finished.Set();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(finished.Wait(TimeSpan.FromSeconds(5)), "OLE Drop did not return promptly.");
        thread.Join();
        if (failure != null) throw failure;
    }
}
