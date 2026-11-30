using System.Reflection;

namespace MultiExplorer.Tests;

[Collection("OperationManager")]
public sealed class FileOperationRefreshTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    [Fact]
    public void CopyBatch_RefreshesEachDestinationWithoutRefreshingSourceOnlyViews()
    {
        var request = new FileOperationRequest
        {
            Kind = FileOperationKind.Copy,
            Sources = [@"C:\left\one\same.txt", @"C:\right\two\same.txt"],
            Destination = @"C:\right\one",
            CopyItems = [new(@"C:\left\one\same.txt", @"C:\right\one"), new(@"C:\right\two\same.txt", @"C:\left\two")],
        };
        Assert.True(FileOperationRefreshPolicy.ShouldRefreshFolder(request, @"C:\right\one"));
        Assert.True(FileOperationRefreshPolicy.ShouldRefreshFolder(request, @"C:\left\two"));
        Assert.False(FileOperationRefreshPolicy.ShouldRefreshFolder(request, @"C:\left\one"));
        Assert.False(FileOperationRefreshPolicy.ShouldRefreshFolder(request, @"C:\right\two"));
        Assert.False(FileOperationRefreshPolicy.ShouldRefreshFolder(request, @"C:\unrelated"));
    }

    [Theory]
    [InlineData(@"\\server\share\source", false)]
    [InlineData(@"\\server\share\source\folder", false)]
    [InlineData(@"C:\destination", true)]
    [InlineData(@"c:\DESTINATION\", true)]
    [InlineData(@"C:\destination\folder", true)]
    [InlineData(@"C:\destination\folder\nested", true)]
    [InlineData(@"C:\destination\unrelated", false)]
    [InlineData(@"C:\destination\folder-other", false)]
    [InlineData(@"C:\destination-other", false)]
    [InlineData(@"C:\", false)]
    [InlineData(@"\\?\C:\destination\folder", true)]
    [InlineData("C:/destination/folder/../folder/nested", true)]
    [InlineData("shell:Downloads", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void NetworkCopy_RefreshesDestinationViewsOnly(string? folder, bool expected)
    {
        var request = new FileOperationRequest
        {
            Kind = FileOperationKind.Copy,
            Sources = [@"\\server\share\source\folder"],
            Destination = @"C:\destination",
        };
        Assert.Equal(expected, FileOperationRefreshPolicy.ShouldRefreshFolder(request, folder));
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(1, true, true)]
    [InlineData(2, true, false)]
    [InlineData(3, true, false)]
    public void OperationKind_ControlsWhichLocationsChange(int kind, bool sourceChanges, bool destinationChanges)
    {
        var request = new FileOperationRequest
        {
            Kind = (FileOperationKind)kind,
            Sources = [@"Z:\source\folder", @"C:\other\file.txt"],
            Destination = @"\\server\target\destination",
        };
        foreach (string folder in new[] { @"Z:\source", @"Z:\source\folder", @"Z:\source\folder\child", @"C:\other" })
            Assert.Equal(sourceChanges, FileOperationRefreshPolicy.ShouldRefreshFolder(request, folder));
        foreach (string folder in new[] { request.Destination, @"\\?\UNC\server\target\destination\folder\child" })
            Assert.Equal(destinationChanges, FileOperationRefreshPolicy.ShouldRefreshFolder(request, folder));
        Assert.False(FileOperationRefreshPolicy.ShouldRefreshFolder(request, @"Z:\source-other"));
    }

    [Fact]
    public void CopyInTheSameFolder_StillRefreshesTheDestination()
    {
        var request = new FileOperationRequest
        {
            Kind = FileOperationKind.Copy, Sources = [@"C:\file.txt"], Destination = @"C:\",
        };
        Assert.True(FileOperationRefreshPolicy.ShouldRefreshFolder(request, @"C:\"));
        Assert.False(FileOperationRefreshPolicy.ShouldRefreshFolder(request, @"C:\unrelated"));
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(1, true, true)]
    [InlineData(2, true, false)]
    public async Task MainFormCompletion_RefreshesOnlyAffectedPaneSnapshots(
        int kind, bool sourceChanges, bool destinationChanges)
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), $"MultiExplorer.Refresh.Tests.{Guid.NewGuid():N}"));
        string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        string destination = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
        string? previousStore = Environment.GetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable);
        Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, Path.Combine(root, "operations"));
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async testWindow =>
            {
                var settings = new AppSettings
                {
                    LeftPanelPath = source, RightPanelPath = destination,
                    LeftPanelTabs = [source], RightPanelTabs = [destination], MinimizeToTray = false,
                };
                using var form = new MainForm(settings, startInSystemTray: true, startupFolder: null,
                    synchronizeStartupRegistration: static () => Task.CompletedTask, saveSettings: static _ => { });
                _ = form.Handle;
                try
                {
                    foreach ((string field, string path) in new[] { ("_leftPanel", source), ("_rightPanel", destination) })
                    {
                        PanelView pane = Get<PanelView>(form, field);
                        Invoke(pane, "AddHostInternal", path);
                        typeof(PanelView).GetField("_active", Instance)!.SetValue(pane, 0);
                    }
                    OperationManager manager = Get<OperationManager>(form, "_operations");
                    var request = new FileOperationRequest
                    {
                        Id = Guid.NewGuid(), Kind = (FileOperationKind)kind,
                        Sources = [Path.Combine(source, "file.txt")],
                        Destination = kind is 0 or 1 ? destination : null,
                    };
                    Get<Dictionary<Guid, FileOperationRequest>>(manager, "_requests")[request.Id] = request;
                    Get<Dictionary<Guid, FileOperationState>>(manager, "_states")[request.Id] = new()
                    {
                        Id = request.Id, Kind = request.Kind, Status = FileOperationStatus.Running,
                    };
                    Invoke(form, "OnOperationsChanged", manager, EventArgs.Empty);
                    DirectorySnapshot beforeSource = await DirectorySnapshotCache.GetAsync(source);
                    DirectorySnapshot beforeDestination = await DirectorySnapshotCache.GetAsync(destination);
                    FileOperationStore.WriteState(new()
                    {
                        Id = request.Id, Kind = request.Kind, Status = FileOperationStatus.Completed, CompletedItems = 1,
                    });
                    await manager.RefreshStatesAsync();
                    DirectorySnapshot afterSource = await DirectorySnapshotCache.GetAsync(source);
                    DirectorySnapshot afterDestination = await DirectorySnapshotCache.GetAsync(destination);
                    Assert.Equal(sourceChanges, !ReferenceEquals(beforeSource, afterSource));
                    Assert.Equal(destinationChanges, !ReferenceEquals(beforeDestination, afterDestination));
                }
                finally { form.Close(); }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(FileOperationStore.DirectoryOverrideEnvironmentVariable, previousStore);
            DirectorySnapshotCache.Invalidate(source);
            DirectorySnapshotCache.Invalidate(destination);
            string temporaryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            if (!root.StartsWith(temporaryRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The test cleanup path is outside the temporary directory.");
            Directory.Delete(root, recursive: true);
        }
    }

    private static T Get<T>(object instance, string name) => (T)instance.GetType().GetField(name, Instance)!.GetValue(instance)!;
    private static void Invoke(object instance, string method, params object[] args) =>
        instance.GetType().GetMethod(method, Instance)!.Invoke(instance, args);
}
