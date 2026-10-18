namespace MultiExplorer.Tests;

public sealed class PanelInitialLoadingTests
{
    [Theory]
    [InlineData(1F)]
    [InlineData(1.5F)]
    [InlineData(2F)]
    [InlineData(2.5F)]
    public void LoadingOverlay_CoversContentAndKeepsNavigationBarsVisible(float scale)
    {
        RunOnSta(() =>
        {
            using var pane = new PanelView { Size = new Size(700, 600) };
            pane.BeginInitialLoading(@"C:\");
            pane.Scale(new SizeF(scale, scale));
            pane.PerformLayout();
            Control overlay = pane.Controls.Find("initialLoadingOverlay", true).Single();
            Label message = Assert.IsType<Label>(
                pane.Controls.Find("initialLoadingMessage", true).Single());
            CommandBar commandBar = pane.Controls.OfType<CommandBar>().Single();

            Assert.True(pane.IsInitialLoading);
            Assert.True(overlay.Visible);
            Assert.True(overlay.Top >= commandBar.Bottom);
            Assert.Equal(pane.DisplayRectangle.Bottom, overlay.Bottom);
            Assert.True(message.Width > 0 && message.Height > 0);
            Assert.False(pane.Controls.OfType<TabBar>().Single().Enabled);
            Assert.False(pane.Controls.OfType<PathBar>().Single().Enabled);
            Assert.True(commandBar.Enabled);
        });
    }

    [Fact]
    public void CompletingLoad_ClearsOverlayAndRestoresNavigation()
    {
        RunOnSta(() =>
        {
            using var pane = new PanelView { Size = new Size(700, 600) };
            pane.BeginInitialLoading(@"C:\");
            pane.CompleteInitialLoading();
            pane.CompleteInitialLoading();

            Assert.False(pane.IsInitialLoading);
            Assert.False(pane.Controls.Find("initialLoadingOverlay", true).Single().Visible);
            Assert.True(pane.Controls.OfType<TabBar>().Single().Enabled);
            Assert.True(pane.Controls.OfType<PathBar>().Single().Enabled);
        });
    }

    [Fact]
    public void LoadingPane_DefersFolderCommandsWhileExitRemainsAvailable()
    {
        RunOnSta(() =>
        {
            using var pane = new PanelView();
            bool exitRequested = false;
            pane.ExitRequested += (_, _) => exitRequested = true;
            pane.BeginInitialLoading(@"C:\");
            pane.ExecuteCommand(CommandBar.Cmd.NewTab);
            pane.ExecuteCommand(CommandBar.Cmd.Exit);

            Assert.Empty(pane.GetAllPaths());
            Assert.True(exitRequested);
        });
    }

    [Fact]
    public void Timeout_KeepsUnlaunchedPaneAndPendingActivationProtected()
    {
        RunOnSta(() =>
        {
            using var pane = new PanelView();
            pane.BeginInitialLoading(@"C:\");
            pane.NavigateTo(@"C:\Windows");
            pane.CompleteInitialLoading(requireActiveHost: true);
            pane.ExecuteCommand(CommandBar.Cmd.NewTab);

            Assert.True(pane.IsInitialLoading);
            Assert.Empty(pane.GetAllPaths());
            Assert.False(pane.Controls.OfType<TabBar>().Single().Enabled);
            Assert.Equal(@"C:\Windows", typeof(PanelView).GetField(
                "_pendingInitialNavigation", System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic)!.GetValue(pane));
        });
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }
}
