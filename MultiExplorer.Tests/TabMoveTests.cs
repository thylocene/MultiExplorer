using System.Reflection;

namespace MultiExplorer.Tests;

public sealed class TabMoveTests
{
    private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(1)]
    [InlineData(25)]
    [InlineData(100)]
    public async Task ConfiguredLimit_AppliesToRestoredNewAndDuplicatedTabs(int maximum)
    {
        await RunOnStaAsync(() =>
        {
            using var pane = new PanelView();
            pane.SetMaximumTabsPerPane(maximum);
            string activePath = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            pane.Launch([.. Enumerable.Repeat(Environment.SystemDirectory, maximum), activePath], maximum);
            Assert.Equal(maximum, pane.GetAllPaths().Count);
            Assert.Equal(maximum - 1, pane.ActiveTabIndex);
            Assert.Equal(activePath, pane.CurrentPath(), ignoreCase: true);
            IssueTabCommand(pane, CommandBar.Cmd.NewTab);
            pane.HandleTabDrop(pane, 0, maximum, copy: true);
            Assert.Equal(maximum, pane.GetAllPaths().Count);
        });
    }

    [Fact]
    public async Task ChangingLimit_KeepsOpenTabsAndUpdatesBothTabButtonsAndDropCapacity()
    {
        await RunOnStaAsync(() =>
        {
            using var source = new PanelView();
            using var target = new PanelView();
            source.Launch([Environment.SystemDirectory]);
            target.Launch([.. Enumerable.Repeat(Environment.SystemDirectory, 3)]);
            ExplorerHost original = source.GetTabHost(0);
            ExplorerHost active = target.GetTabHost(0);
            target.SetMaximumTabsPerPane(1);
            Assert.Equal(3, target.GetAllPaths().Count);
            Assert.False(target.CanAddTab);
            IssueTabCommand(target, CommandBar.Cmd.NewTab);
            source.HandleTabDrop(target, 0, 3);
            source.HandleTabDrop(target, 0, 3, copy: true);
            Assert.Equal(3, target.GetAllPaths().Count);
            Assert.Same(original, source.GetTabHost(0));
            Assert.Same(active, target.GetTabHost(0));
            Assert.False(active.IsDisposed);

            target.SetMaximumTabsPerPane(5);
            Assert.True(target.CanAddTab);
            source.HandleTabDrop(target, 0, 3, copy: true);
            source.HandleTabDrop(target, 0, 4);
            Assert.Equal(5, target.GetAllPaths().Count);
            Assert.Same(original, target.GetTabHost(4));
            Assert.False(target.CanAddTab);

            using var tabs = CreateOverflowTabBar();
            int added = 0;
            tabs.AddTabRequested += (_, _) => added++;
            tabs.MaximumTabs = 25;
            PaintTabs(tabs);
            Rectangle add = TabField<Rectangle>(tabs, "_addHit");
            InvokeMouse(tabs, "OnMouseDown", MouseButtons.Left, add.Left + 3, add.Top + 3);
            Assert.Equal(1, added);
            tabs.MaximumTabs = 1;
            PaintTabs(tabs);
            InvokeMouse(tabs, "OnMouseDown", MouseButtons.Left, add.Left + 3, add.Top + 3);
            Assert.Equal(1, added);
        });
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(11, 9)]
    [InlineData(99, 9)]
    public async Task Launch_LimitsOlderSessionsAndPreservesTheActiveFolder(int savedActive, int expectedActive)
    {
        await RunOnStaAsync(() =>
        {
            using var pane = new PanelView();
            List<string> paths = [.. Enumerable.Repeat(Environment.SystemDirectory, 11),
                Environment.GetFolderPath(Environment.SpecialFolder.Windows)];
            string expectedPath = paths[Math.Clamp(savedActive, 0, paths.Count - 1)];
            pane.Launch(paths, savedActive);
            Assert.Equal(10, pane.GetAllPaths().Count);
            Assert.Equal(12, paths.Count);
            Assert.Equal(expectedActive, pane.ActiveTabIndex);
            Assert.Equal(expectedPath, pane.CurrentPath(), ignoreCase: true);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FullPane_RejectsAdditionalTabsWithoutRemovingTheSource(bool copy)
    {
        await RunOnStaAsync(() =>
        {
            using var source = new PanelView();
            using var target = new PanelView();
            source.Launch([Environment.SystemDirectory]);
            target.Launch([.. Enumerable.Repeat(Environment.SystemDirectory, 10)]);
            ExplorerHost original = source.GetTabHost(0)!;
            ExplorerHost selected = target.GetTabHost(0)!;

            IssueTabCommand(target, CommandBar.Cmd.NewTab);
            target.HandleTabDrop(target, 0, 10, copy: true);
            source.HandleTabDrop(target, 0, 10, copy);
            Assert.Equal(10, target.GetAllPaths().Count);
            Assert.Single(source.GetAllPaths());
            Assert.Same(original, source.GetTabHost(0));
            Assert.False(original.IsDisposed);
            Assert.Same(selected, target.GetTabHost(target.ActiveTabIndex));

            // Reordering a full pane still works and keeps the active host.
            target.HandleTabDrop(target, 0, 10);
            Assert.Same(selected, target.GetTabHost(9));
            Assert.Equal(9, target.ActiveTabIndex);
            IssueTabCommand(target, CommandBar.Cmd.CloseTab);
            IssueTabCommand(target, CommandBar.Cmd.NewTab);
            Assert.Equal(10, target.GetAllPaths().Count);
        });
    }

    [Fact]
    public async Task ControlW_ClosesOnlyTheActiveTabAndKeepsTheLastTab()
    {
        await PanelInitialLoadingTests.RunOnStaAsync(async owner =>
        {
            using var pane = new PanelView();
            owner.Controls.Add(pane);
            pane.Launch([Environment.SystemDirectory, Environment.SystemDirectory,
                Environment.SystemDirectory], activeTabIndex: 1);
            ExplorerHost first = pane.GetTabHost(0)!;
            ExplorerHost closing = pane.GetTabHost(1)!;
            ExplorerHost last = pane.GetTabHost(2)!;
            CommandBar.Cmd close = MainForm.GetApplicationShortcut(0x0100, (IntPtr)Keys.W, Keys.Control)!.Value;
            IssueTabCommand(pane, close);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!closing.IsDisposed) await Task.Delay(20, timeout.Token);
            Assert.True(closing.IsDisposed);
            Assert.Equal(2, pane.GetAllPaths().Count);
            Assert.Same(last, pane.GetTabHost(pane.ActiveTabIndex));
            IssueTabCommand(pane, close);
            IssueTabCommand(pane, close);
            while (pane.GetAllPaths().Count != 1) await Task.Delay(20, timeout.Token);
            Assert.Single(pane.GetAllPaths());
            Assert.Same(first, pane.GetTabHost(0));
            Assert.False(first.IsDisposed);
        });
    }

    [Fact]
    public async Task Overflow_ArrowsAndWheelReachEveryTabWithoutChangingSelection()
    {
        await RunOnStaAsync(() =>
        {
            using var tabs = CreateOverflowTabBar();
            var left = (Button)tabs.Controls["scrollTabsLeft"]!;
            var right = (Button)tabs.Controls["scrollTabsRight"]!;
            Assert.True(right.Visible);
            Assert.False(left.Enabled);
            Assert.True(right.Enabled);
            int selected = -1;
            tabs.TabSelected += (_, index) => selected = index;
            int offset = TabField<int>(tabs, "_scrollOffset");
            for (int i = 0; i < 15 && right.Enabled; i++)
            {
                right.PerformClick();
                PaintTabs(tabs);
                Assert.True(TabField<int>(tabs, "_scrollOffset") > offset);
                offset = TabField<int>(tabs, "_scrollOffset");
            }
            Assert.False(right.Enabled);
            Assert.True(left.Enabled);
            Assert.Equal(-1, selected);
            Assert.Equal(0, TabField<int>(tabs, "_active"));
            Rectangle viewport = TabField<Rectangle>(tabs, "_tabViewport");
            var hits = TabField<List<(Rectangle Tab, Rectangle Close)>>(tabs, "_hits");
            Assert.True(viewport.Contains(hits[^1].Tab));
            InvokeMouse(tabs, "OnMouseDown", MouseButtons.Left, hits[^1].Tab.Left + 10, 20);
            Assert.Equal(9, selected);

            typeof(TabBar).GetMethod("OnMouseWheel", InstanceFlags)!.Invoke(tabs,
                [new HandledMouseEventArgs(MouseButtons.None, 0, viewport.Left + 10, 20, 120)]);
            PaintTabs(tabs);
            Assert.True(TabField<int>(tabs, "_scrollOffset") < offset);
            for (int i = 0; i < 15 && left.Enabled; i++)
            {
                left.PerformClick();
                PaintTabs(tabs);
            }
            Assert.Equal(0, TabField<int>(tabs, "_scrollOffset"));
            Assert.False(left.Enabled);
        });
    }

    [Fact]
    public async Task Overflow_SelectionKeyboardAndResizeKeepTheRequestedTabVisible()
    {
        await RunOnStaAsync(() =>
        {
            using var tabs = CreateOverflowTabBar();
            tabs.SetActiveTab(9);
            PaintTabs(tabs);
            AssertTabVisible(tabs, 9);
            tabs.Width = 300;
            PaintTabs(tabs);
            AssertTabVisible(tabs, 9);
            PressTabKey(tabs, Keys.Home);
            PaintTabs(tabs);
            AssertTabVisible(tabs, 0);
            PressTabKey(tabs, Keys.End);
            PaintTabs(tabs);
            AssertTabVisible(tabs, 9);
            int selected = -1;
            tabs.TabSelected += (_, index) => selected = index;
            PressTabKey(tabs, Keys.Enter);
            Assert.Equal(9, selected);
            tabs.Width = 3000;
            PaintTabs(tabs);
            Assert.Equal(0, TabField<int>(tabs, "_scrollOffset"));
            Assert.False(tabs.Controls["scrollTabsLeft"]!.Visible);
            Assert.False(tabs.Controls["scrollTabsRight"]!.Visible);
            AssertTabVisible(tabs, 9);
        });
    }

    [Fact]
    public async Task Overflow_HiddenTabsCannotReceiveClicksAndAddStaysDisabledAtLimit()
    {
        await RunOnStaAsync(() =>
        {
            using var tabs = CreateOverflowTabBar();
            int selected = -1, additions = 0;
            tabs.TabSelected += (_, index) => selected = index;
            tabs.AddTabRequested += (_, _) => additions++;
            Rectangle add = TabField<Rectangle>(tabs, "_addHit");
            Rectangle viewport = TabField<Rectangle>(tabs, "_tabViewport");
            Assert.True(tabs.ClientRectangle.Contains(add));
            InvokeMouse(tabs, "OnMouseDown", MouseButtons.Left, viewport.Right + 1, 20);
            InvokeMouse(tabs, "OnMouseDown", MouseButtons.Left, add.Left + 3, add.Top + 3);
            Assert.Equal(-1, selected);
            Assert.Equal(0, additions);
            string[] labels = [.. Enumerable.Range(1, 9).Select(i => $"Folder {i}")];
            tabs.SetTabs(labels, labels, 8);
            PaintTabs(tabs);
            add = TabField<Rectangle>(tabs, "_addHit");
            InvokeMouse(tabs, "OnMouseDown", MouseButtons.Left, add.Left + 3, add.Top + 3);
            Assert.Equal(1, additions);
        });
    }

    private static void IssueTabCommand(PanelView pane, CommandBar.Cmd command) =>
        typeof(PanelView).GetMethod("OnCommandIssued", InstanceFlags)!.Invoke(pane, [null, command]);

    private static T TabField<T>(TabBar tabs, string name) =>
        (T)typeof(TabBar).GetField(name, InstanceFlags)!.GetValue(tabs)!;

    private static void PressTabKey(TabBar tabs, Keys keys) =>
        typeof(TabBar).GetMethod("ProcessCmdKey", InstanceFlags)!.Invoke(tabs, [new Message(), keys]);

    private static void AssertTabVisible(TabBar tabs, int index) =>
        Assert.True(TabField<Rectangle>(tabs, "_tabViewport").Contains(
            TabField<List<(Rectangle Tab, Rectangle Close)>>(tabs, "_hits")[index].Tab));

    private static TabBar CreateOverflowTabBar()
    {
        var tabs = new TabBar { Width = 440 };
        _ = tabs.Handle;
        string[] labels = [.. Enumerable.Range(1, 10).Select(i => $"Folder {i}")];
        tabs.SetTabs(labels, labels, 0);
        PaintTabs(tabs);
        return tabs;
    }

    private static void PaintTabs(TabBar tabs)
    {
        using var bitmap = new Bitmap(tabs.Width, tabs.Height);
        using Graphics graphics = Graphics.FromImage(bitmap);
        typeof(TabBar).GetMethod("OnPaint", InstanceFlags)!
            .Invoke(tabs, [new PaintEventArgs(graphics, tabs.ClientRectangle)]);
    }

    [Fact]
    public async Task TabClick_WithSmallPointerMovement_OnlySelectsTheTab()
    {
        await RunOnStaAsync(() =>
        {
            using var tabs = CreatePaintedTabBar();
            int selections = 0;
            int addRequests = 0;
            int dropRequests = 0;
            tabs.TabSelected += (_, index) =>
            {
                Assert.Equal(0, index);
                selections++;
            };
            tabs.AddTabRequested += (_, _) => addRequests++;
            tabs.TabDropRequested += (_, _) => dropRequests++;
            tabs.TabDroppedOnPaneRequested += (_, _, _) => dropRequests++;

            InvokeMouse(tabs, "OnMouseDown", MouseButtons.Left, 20, 20);
            // This exceeds Windows' usual 2-pixel drag tolerance, but remains a
            // normal click with a little hand movement rather than a tab drag.
            Assert.False(tabs.TryTakeTabDragSource(
                new MouseEventArgs(MouseButtons.Left, 0, 24, 23, 0), out _));
            InvokeMouse(tabs, "OnMouseUp", MouseButtons.Left, 24, 23);

            Assert.False(tabs.TryTakeTabDragSource(
                new MouseEventArgs(MouseButtons.Left, 0, 200, 20, 0), out _));
            Assert.Equal(1, selections);
            Assert.Equal(0, addRequests);
            Assert.Equal(0, dropRequests);
        });
    }

    [Fact]
    public async Task TabPress_WithDeliberateMovement_StartsOneDrag()
    {
        await RunOnStaAsync(() =>
        {
            using var tabs = CreatePaintedTabBar();
            InvokeMouse(tabs, "OnMouseDown", MouseButtons.Left, 20, 20);
            int distance = Math.Max(20 * tabs.DeviceDpi / 96,
                SystemInformation.DragSize.Width);
            var move = new MouseEventArgs(MouseButtons.Left, 0,
                20 + distance, 20, 0);

            Assert.True(tabs.TryTakeTabDragSource(move, out int sourceIndex));
            Assert.Equal(0, sourceIndex);
            Assert.False(tabs.TryTakeTabDragSource(move, out _));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TabPress_AfterCaptureOrMouseButtonIsLost_CannotStartADrag(
        bool captureLost)
    {
        await RunOnStaAsync(() =>
        {
            using var tabs = CreatePaintedTabBar();
            InvokeMouse(tabs, "OnMouseDown", MouseButtons.Left, 20, 20);

            if (captureLost)
                typeof(TabBar).GetMethod("OnMouseCaptureChanged",
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(tabs, [EventArgs.Empty]);
            else
                InvokeMouse(tabs, "OnMouseMove", MouseButtons.None, 24, 23);

            Assert.False(tabs.TryTakeTabDragSource(
                new MouseEventArgs(MouseButtons.Left, 0, 200, 20, 0), out _));
        });
    }

    [Fact]
    public async Task NewPressOnAddButton_DoesNotReuseAnEarlierTabDragCandidate()
    {
        await RunOnStaAsync(() =>
        {
            using var tabs = CreatePaintedTabBar();
            int addRequests = 0;
            tabs.AddTabRequested += (_, _) => addRequests++;
            InvokeMouse(tabs, "OnMouseDown", MouseButtons.Left, 20, 20);
            var addBounds = (Rectangle)typeof(TabBar).GetField("_addHit",
                System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.NonPublic)!.GetValue(tabs)!;
            InvokeMouse(tabs, "OnMouseDown", MouseButtons.Left,
                addBounds.Left + addBounds.Width / 2,
                addBounds.Top + addBounds.Height / 2);

            Assert.Equal(1, addRequests);
            Assert.False(tabs.TryTakeTabDragSource(
                new MouseEventArgs(MouseButtons.Left, 0, 400, 20, 0), out _));
        });
    }

    [Theory]
    [InlineData(true, true, false, 500, 100, true)]
    [InlineData(false, true, false, 500, 100, false)]
    [InlineData(true, false, false, 500, 100, false)]
    [InlineData(true, true, true, 500, 100, false)]
    [InlineData(true, true, false, 100, 100, false)]
    public void TabDroppedOutside_OpensExplorerOnlyForEnabledCompletedOutsideDrop(
        bool enabled,
        bool dropCompleted,
        bool tabDropHandled,
        int dropX,
        int dropY,
        bool expected)
    {
        var ownerBounds = new Rectangle(0, 0, 400, 300);

        Assert.Equal(expected, TabBar.ShouldOpenExplorerAfterDrag(
            enabled, dropCompleted, tabDropHandled, ownerBounds,
            new Point(dropX, dropY)));
    }

    [Theory]
    [InlineData(true, false, true, true)]
    [InlineData(false, false, true, false)]
    [InlineData(true, true, true, false)]
    [InlineData(true, false, false, false)]
    public void PaneDrop_IsHandledOnlyOnceForCompletedDrop(
        bool dropCompleted, bool tabDropHandled, bool overPane,
        bool expected)
    {
        Assert.Equal(expected, TabBar.ShouldHandlePaneDrop(
            dropCompleted, tabDropHandled, overPane));
    }

    [Theory]
    [InlineData(false, DragDropEffects.Move)]
    [InlineData(true, DragDropEffects.Copy)]
    public void PaneDrop_UsesControlToCopy(
        bool controlPressed, DragDropEffects expected)
    {
        Assert.Equal(expected, TabBar.EffectForPaneDrop(controlPressed));
    }

    [Theory]
    [InlineData(true, false, false, true, false, (int)TabDragFeedbackState.ReorderInCurrentPane)]
    [InlineData(true, false, false, true, true, (int)TabDragFeedbackState.DuplicateInCurrentPane)]
    [InlineData(false, true, false, true, false, (int)TabDragFeedbackState.OpenInFileExplorer)]
    [InlineData(false, true, false, true, true, (int)TabDragFeedbackState.OpenInFileExplorer)]
    [InlineData(false, true, false, false, true, (int)TabDragFeedbackState.Hidden)]
    [InlineData(false, false, true, true, false, (int)TabDragFeedbackState.MoveToOtherPane)]
    [InlineData(false, false, true, true, true, (int)TabDragFeedbackState.CopyToOtherPane)]
    [InlineData(false, false, false, true, true, (int)TabDragFeedbackState.Hidden)]
    public void DragFeedback_DescribesAvailableActionAtDropPosition(
        bool withinSourcePane,
        bool outsideOwner,
        bool overOtherPane,
        bool enabled,
        bool controlPressed,
        int expected)
    {
        Assert.Equal((TabDragFeedbackState)expected, TabBar.GetDragFeedbackState(
            withinSourcePane, outsideOwner, overOtherPane,
            enabled, controlPressed));
    }

    [Fact]
    public void DragFeedback_DescribesReorderInCurrentPane()
    {
        Assert.Equal("Reorder tabs in current pane",
            TabDragFeedbackWindow.GetActionText(
                TabDragFeedbackState.ReorderInCurrentPane));
    }

    [Fact]
    public void DragFeedback_DescribesDuplicateInCurrentPane()
    {
        Assert.Equal("Duplicate in current pane",
            TabDragFeedbackWindow.GetActionText(
                TabDragFeedbackState.DuplicateInCurrentPane));
    }

    [Fact]
    public void DragFeedback_DescribesMoveToOtherPane()
    {
        Assert.Equal("Move tab to other pane",
            TabDragFeedbackWindow.GetActionText(
                TabDragFeedbackState.MoveToOtherPane));
    }

    [Fact]
    public void DragFeedback_DescribesCopyToOtherPane()
    {
        Assert.Equal("Copy tab to other pane",
            TabDragFeedbackWindow.GetActionText(
                TabDragFeedbackState.CopyToOtherPane));
    }

    [Fact]
    public async Task Launch_RestoresTheSelectedTabAndClampsStaleIndexes()
    {
        await RunOnStaAsync(() =>
        {
            string first = Environment.GetFolderPath(
                Environment.SpecialFolder.Windows);
            string second = Environment.SystemDirectory;
            using var left = new PanelView();
            using var right = new PanelView();

            left.Launch([first, second], activeTabIndex: 1);
            right.Launch([first, second], activeTabIndex: 99);

            Assert.Equal(1, left.ActiveTabIndex);
            Assert.Equal(second, left.CurrentPath());
            Assert.Equal(1, right.ActiveTabIndex);
            Assert.Equal(second, right.CurrentPath());
            Assert.Equal([first, second], left.GetAllPaths(),
                StringComparer.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task ControlDropWithinPane_DuplicatesAtTheEnd()
    {
        await RunOnStaAsync(() =>
        {
            string first = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string second = Environment.SystemDirectory;
            using var pane = new PanelView();
            pane.Launch([first, second]);
            ExplorerHost original = pane.GetTabHost(0);

            pane.HandleTabDrop(pane, 0, 0, copy: true);

            Assert.Equal([first, second, first], pane.GetAllPaths(),
                StringComparer.OrdinalIgnoreCase);
            Assert.NotSame(original, pane.GetTabHost(2));
            Assert.Same(original, pane.GetTabHost(0));
            Assert.Equal(2, pane.ActiveTabIndex);
        });
    }

    [Theory]
    [InlineData(0, 4, 0, new[] { 1, 2, 3, 0 }, 3)]
    [InlineData(3, 0, 3, new[] { 3, 0, 1, 2 }, 0)]
    [InlineData(0, 3, 0, new[] { 1, 2, 0, 3 }, 2)]
    [InlineData(3, 1, 3, new[] { 0, 3, 1, 2 }, 1)]
    [InlineData(1, 1, 1, new[] { 0, 1, 2, 3 }, 1)]
    [InlineData(1, 2, 1, new[] { 0, 1, 2, 3 }, 1)]
    [InlineData(0, 4, 2, new[] { 1, 2, 3, 0 }, 1)]
    [InlineData(3, 0, 1, new[] { 3, 0, 1, 2 }, 2)]
    [InlineData(0, 99, 0, new[] { 1, 2, 3, 0 }, 3)]
    [InlineData(3, -1, 3, new[] { 3, 0, 1, 2 }, 0)]
    public async Task DropWithinPane_ReordersExistingHostsAndPreservesActiveTab(
        int sourceIndex, int insertionIndex, int activeIndex,
        int[] expectedOrder, int expectedActiveIndex)
    {
        await RunOnStaAsync(() =>
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string[] paths = [windows, Environment.SystemDirectory,
                Path.GetPathRoot(windows)!, Path.Combine(windows, "Temp")];
            using var pane = new PanelView();
            pane.Launch([.. paths], activeIndex);
            ExplorerHost[] hosts = Enumerable.Range(0, paths.Length)
                .Select(pane.GetTabHost).ToArray();
            ExplorerHost activeHost = hosts[activeIndex];
            IntPtr activeHandle = activeHost.Handle;
            Control? activeParent = activeHost.Parent;

            pane.HandleTabDrop(pane, sourceIndex, insertionIndex);

            Assert.Equal(expectedOrder.Select(index => paths[index]), pane.GetAllPaths(),
                StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < expectedOrder.Length; i++)
            {
                Assert.Same(hosts[expectedOrder[i]], pane.GetTabHost(i));
                Assert.False(pane.GetTabHost(i).IsDisposed);
            }
            Assert.Equal(expectedActiveIndex, pane.ActiveTabIndex);
            Assert.Same(activeHost, pane.GetTabHost(pane.ActiveTabIndex));
            Assert.Equal(activeHandle, activeHost.Handle);
            Assert.Same(activeParent, activeHost.Parent);
            Assert.Equal(paths[activeIndex], pane.CurrentPath());
        });
    }

    [Fact]
    public async Task DropOnlyTabWithinPane_KeepsTheExistingTab()
    {
        await RunOnStaAsync(() =>
        {
            using var pane = new PanelView();
            pane.Launch([Environment.SystemDirectory]);
            ExplorerHost original = pane.GetTabHost(0);

            pane.HandleTabDrop(pane, 0, 1);

            Assert.Single(pane.GetAllPaths());
            Assert.Same(original, pane.GetTabHost(0));
            Assert.Equal(0, pane.ActiveTabIndex);
        });
    }

    [Theory]
    [InlineData(true, false, false, 0)]
    [InlineData(true, false, false, 1)]
    [InlineData(true, false, false, 2)]
    [InlineData(true, true, true, 0)]
    [InlineData(true, false, true, 0)]
    [InlineData(true, true, false, 1)]
    [InlineData(false, false, false, 0)]
    [InlineData(false, true, true, 1)]
    [InlineData(false, false, true, 0)]
    [InlineData(false, true, false, 1)]
    public async Task TabStripDrop_UsesDropPositionAndCurrentControlKey(
        bool samePane, bool controlDuringHover, bool controlAtDrop, int gap)
    {
        await RunOnStaAsync(() =>
        {
            using var source = CreatePaintedTabBar();
            using var other = CreatePaintedTabBar();
            TabBar target = samePane ? source : other;
            const System.Reflection.BindingFlags instanceFlags =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            const System.Reflection.BindingFlags staticFlags =
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            var sourceField = typeof(TabBar).GetField("s_dragSource", staticFlags)!;
            var indexField = typeof(TabBar).GetField("s_dragSourceIndex", staticFlags)!;
            var handledField = typeof(TabBar).GetField("s_tabDropHandled", staticFlags)!;
            var markerField = typeof(TabBar).GetField("_dropIndex", instanceFlags)!;
            var hits = (List<(Rectangle Tab, Rectangle Close)>)typeof(TabBar)
                .GetField("_hits", instanceFlags)!.GetValue(target)!;
            Point hoverPosition = target.PointToScreen(new Point(hits[0].Tab.Left + 1, 15));
            Point dropPosition = target.PointToScreen(new Point(
                gap < hits.Count ? hits[gap].Tab.Left + 1 : hits[^1].Tab.Right + 8, 15));
            var data = new DataObject();
            data.SetData("MultiExplorer.TabDrag", "tab");
            var requests = new List<TabDropRequestedEventArgs>();
            target.TabDropRequested += (_, e) => requests.Add(e);
            sourceField.SetValue(null, source);
            indexField.SetValue(null, 1);
            handledField.SetValue(null, false);
            try
            {
                var hover = new DragEventArgs(data, controlDuringHover ? 8 : 0,
                    hoverPosition.X, hoverPosition.Y,
                    DragDropEffects.Move | DragDropEffects.Copy, DragDropEffects.None);
                typeof(TabBar).GetMethod("OnDragOver", instanceFlags)!.Invoke(target, [hover]);
                Assert.Equal(controlDuringHover ? DragDropEffects.Copy : DragDropEffects.Move,
                    hover.Effect);
                Assert.Equal(samePane && controlDuringHover ? 2 : 0,
                    (int)markerField.GetValue(target)!);

                var drop = new DragEventArgs(data, controlAtDrop ? 8 : 0,
                    dropPosition.X, dropPosition.Y,
                    DragDropEffects.Move | DragDropEffects.Copy, DragDropEffects.None);
                typeof(TabBar).GetMethod("OnDragDrop", instanceFlags)!.Invoke(target, [drop]);

                TabDropRequestedEventArgs request = Assert.Single(requests);
                Assert.Same(source, request.Source);
                Assert.Equal(1, request.SourceIndex);
                Assert.Equal(controlAtDrop, request.Copy);
                Assert.Equal(samePane && controlAtDrop ? 2 : gap, request.TargetIndex);
                Assert.Equal(controlAtDrop ? DragDropEffects.Copy : DragDropEffects.Move,
                    drop.Effect);
                Assert.Equal(-1, (int)markerField.GetValue(target)!);
                Assert.True((bool)handledField.GetValue(null)!);
            }
            finally
            {
                sourceField.SetValue(null, null);
                indexField.SetValue(null, -1);
                handledField.SetValue(null, false);
            }
        });
    }

    [Fact]
    public async Task DropAcrossPanes_MovesTabToRequestedPosition()
    {
        await RunOnStaAsync(() =>
        {
            string first = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string second = Environment.SystemDirectory;
            string existing = Path.GetPathRoot(first)!;
            using var source = new PanelView();
            using var target = new PanelView();
            source.Launch([first, second]);
            target.Launch([existing]);
            ExplorerHost movedHost = source.GetTabHost(1);

            source.HandleTabDrop(target, 1, 0);

            Assert.Equal([first], source.GetAllPaths(),
                StringComparer.OrdinalIgnoreCase);
            Assert.Equal([second, existing], target.GetAllPaths(),
                StringComparer.OrdinalIgnoreCase);
            Assert.Same(movedHost, target.GetTabHost(0));
            Assert.False(movedHost.IsDisposed);
        });
    }

    [Fact]
    public async Task ControlDropAcrossPanes_CopiesTabToRequestedPosition()
    {
        await RunOnStaAsync(() =>
        {
            string copied = Environment.SystemDirectory;
            string existing = Path.GetPathRoot(copied)!;
            using var source = new PanelView();
            using var target = new PanelView();
            source.Launch([copied]);
            target.Launch([existing]);
            ExplorerHost originalHost = source.GetTabHost(0);

            source.HandleTabDrop(target, 0, 0, copy: true);

            Assert.Equal([copied], source.GetAllPaths(),
                StringComparer.OrdinalIgnoreCase);
            Assert.Equal([copied, existing], target.GetAllPaths(),
                StringComparer.OrdinalIgnoreCase);
            Assert.Same(originalHost, source.GetTabHost(0));
            Assert.NotSame(originalHost, target.GetTabHost(0));
            Assert.False(originalHost.IsDisposed);
        });
    }

    [Fact]
    public async Task DropOnlyTabAcrossPanes_OpensDefaultTabInSource()
    {
        await RunOnStaAsync(() =>
        {
            string moved = Environment.SystemDirectory;
            string existing = Path.GetPathRoot(moved)!;
            using var source = new PanelView();
            using var target = new PanelView();
            source.Launch([moved]);
            target.Launch([existing]);
            ExplorerHost movedHost = source.GetTabHost(0);
            IntPtr originalHandle = movedHost.Handle;

            source.HandleTabDrop(target, 0, 1);

            Assert.Equal([@"C:\"], source.GetAllPaths(),
                StringComparer.OrdinalIgnoreCase);
            Assert.Equal([existing, moved], target.GetAllPaths(),
                StringComparer.OrdinalIgnoreCase);
            Assert.Same(movedHost, target.GetTabHost(1));
            Assert.Equal(originalHandle, movedHost.Handle);
        });
    }

    private static TabBar CreatePaintedTabBar()
    {
        var tabs = new TabBar { Width = 600 };
        tabs.SetTabs(["First folder", "Second folder"], [@"C:\First", @"C:\Second"], 0);
        using var bitmap = new Bitmap(tabs.Width, tabs.Height);
        using Graphics graphics = Graphics.FromImage(bitmap);
        typeof(TabBar).GetMethod("OnPaint",
            System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(tabs, [new PaintEventArgs(graphics, tabs.ClientRectangle)]);
        return tabs;
    }

    private static void InvokeMouse(TabBar tabs, string method,
        MouseButtons button, int x, int y) =>
        typeof(TabBar).GetMethod(method,
            System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(tabs, [new MouseEventArgs(button, 1, x, y, 0)]);

    private static async Task RunOnStaAsync(Action action)
    {
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                action();
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task;
    }
}
