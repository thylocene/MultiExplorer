using System.Reflection;
namespace MultiExplorer.Tests;
[Collection(nameof(ThemePaletteCollection))]
public sealed class NetworkNavigationStateTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string MissingShare = @"\\127.0.0.1\missing-share\folder";

    [Fact]
    public void NetworkNavigation_InvalidatesEarlierShellPathReports()
    {
        // Browser-STA folder reports are written only while their captured
        // generation is current. A network navigation must advance it.
        using var host = new ExplorerHost(AppContext.BaseDirectory);
        int before = Field<int>(host, "_networkProbeGeneration");
        host.NavigateTo(MissingShare);
        Assert.NotEqual(before, Field<int>(host, "_networkProbeGeneration"));
        Assert.Equal(MissingShare, host.GetCurrentPath());
    }

    [Fact]
    public void NavigationPaneRebuild_RevertsWhenAvailabilityCheckFails()
    {
        using var host = new ExplorerHost(MissingShare);
        FieldInfo cancellationField = typeof(ExplorerHost)
            .GetField("_itemCountWorkerCancellation", Hidden)!;
        object original = cancellationField.GetValue(host)!;
        var broken = new CancellationTokenSource();
        broken.Dispose(); // Reading Token now throws ObjectDisposedException.
        cancellationField.SetValue(host, broken);
        try
        {
            SetField(host, "_renderedNavPaneVisible", true);
            SetField(host, "_showNavPane", false);
            var task = (Task)typeof(ExplorerHost)
                .GetMethod("RecreateNetworkBrowserAsync", Hidden)!
                .Invoke(host, [MissingShare, false, 0])!;
            Assert.True(task.IsCompletedSuccessfully);
            Assert.True(host.IsNavPaneVisible);
        }
        finally { cancellationField.SetValue(host, original); }
    }

    [Fact]
    public async Task LeavingUnavailableShareAfterThemeChange_OpensLocalFolderInNewBrowser()
    {
        string target = Path.Combine(Path.GetTempPath(), $"MultiExplorer-NetworkTheme-{Guid.NewGuid():N}");
        Directory.CreateDirectory(target);
        try
        {
            await PanelInitialLoadingTests.RunOnStaAsync(async form =>
            {
                using var host = new ExplorerHost(AppContext.BaseDirectory) { Dock = DockStyle.Fill };
                var launched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                host.InitialNavigationCompleted += (_, _) => launched.TrySetResult();
                form.Controls.Add(host);
                host.LaunchExplorer();
                await launched.Task.WaitAsync(TimeSpan.FromSeconds(10));
                object oldThread = Field<object>(host, "_browserThread");

                // An open share stopped responding, then the theme changed.
                SetField(host, "_currentPath", MissingShare);
                SetField(host, "_networkPathStatus", NetworkPathStatus.Unavailable);
                host.RecreateForTheme();
                Assert.True(Field<bool>(host, "_pendingNetworkThemeRebuild"));

                host.NavigateTo(target);
                var waited = System.Diagnostics.Stopwatch.StartNew();
                while (waited.Elapsed < TimeSpan.FromSeconds(10)
                    && (typeof(ExplorerHost).GetField("_browserThread", Hidden)!.GetValue(host) is not { } thread
                        || ReferenceEquals(thread, oldThread)
                        || typeof(ExplorerHost).GetField("_browser", Hidden)!.GetValue(host) is null))
                    await Task.Delay(50);

                Assert.NotSame(oldThread, Field<object>(host, "_browserThread"));
                Assert.NotNull(Field<object>(host, "_browser"));
                Assert.False(Field<bool>(host, "_pendingNetworkThemeRebuild"));
                Assert.Equal(NetworkPathStatus.NotNetwork, host.NetworkStatus);
                Assert.Equal(target, host.GetCurrentPath());
            });
        }
        finally { Directory.Delete(target, recursive: true); }
    }

    private static T Field<T>(object owner, string name) =>
        (T)typeof(ExplorerHost).GetField(name, Hidden)!.GetValue(owner)!;

    private static void SetField(object owner, string name, object value) =>
        typeof(ExplorerHost).GetField(name, Hidden)!.SetValue(owner, value);
}
