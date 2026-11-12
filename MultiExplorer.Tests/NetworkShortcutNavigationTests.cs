using System.Reflection;
using System.Runtime.InteropServices;

namespace MultiExplorer.Tests;

[Collection(nameof(ThemePaletteCollection))]
public sealed class NetworkShortcutNavigationTests
{
    private const string ShortcutsRoot = @"C:\Users\fixture\Network Shortcuts";

    [Theory]
    [InlineData(null)]
    [InlineData(ShortcutsRoot)]
    [InlineData(ShortcutsRoot + @" old\storage_sdb")]
    [InlineData(ShortcutsRoot + @"\..\ordinary-folder")]
    [InlineData(ShortcutsRoot + @"\present-shortcut\nested-folder")]
    [InlineData(@"C:\ordinary-folder")]
    [InlineData(@"\\192.0.2.1\share")]
    [InlineData("shell:MyComputerFolder")]
    public void UnrelatedAndVirtualPathsAreNeverProbed(string? path)
    {
        Assert.Null(NetworkShortcutNavigation.TryGetTarget(path, ShortcutsRoot,
            _ => throw new InvalidOperationException("No filesystem access expected.")));
    }

    [Fact]
    public void ResolutionUsesTheSavedTargetWithoutProbingTheDestination()
    {
        string path = Path.Combine(ShortcutsRoot, "storage_sdb");
        const string target = @"\\192.0.2.1\saved-share";
        Assert.Equal(target, NetworkShortcutNavigation.TryGetTarget(path, ShortcutsRoot, link =>
        {
            Assert.Equal(Path.Combine(path, "target.lnk"), link);
            return target;
        }));
        Assert.Null(NetworkShortcutNavigation.TryGetTarget(path,
            @"\\192.0.2.1\roaming-profile", _ => throw new InvalidOperationException()));
        Assert.Null(NetworkShortcutNavigation.TryGetTarget(path, ShortcutsRoot, _ => path));
        Assert.Null(NetworkShortcutNavigation.TryGetTarget(path, ShortcutsRoot, _ => "relative-target"));
    }

    [Fact]
    public void MissingOrUnreadableLocalMetadataDoesNotClassifyTheNamespaceItemAsRemoved()
    {
        string path = Path.Combine(ShortcutsRoot, "storage_sdb");
        Assert.Null(NetworkShortcutNavigation.TryGetTarget(path, ShortcutsRoot,
            _ => throw new DirectoryNotFoundException()));
        Assert.Null(NetworkShortcutNavigation.TryGetTarget(path, ShortcutsRoot,
            _ => throw new FileNotFoundException()));
        Assert.Null(NetworkShortcutNavigation.TryGetTarget(path, ShortcutsRoot,
            _ => throw new UnauthorizedAccessException()));
        Assert.Null(NetworkShortcutNavigation.TryGetTarget(path, ShortcutsRoot,
            _ => throw new IOException("Metadata unavailable.")));
        Assert.Null(NetworkShortcutNavigation.TryGetTarget(path, ShortcutsRoot,
            _ => throw new COMException("Invalid shortcut.")));
    }

    [Fact]
    public async Task RecreatedShellLinkUsesItsNewTargetWithoutCachingTheOldOne()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.NetworkLocation.");
        try
        {
            string entry = Directory.CreateDirectory(Path.Combine(root.FullName, "storage_sdb")).FullName;
            string first = Directory.CreateDirectory(Path.Combine(root.FullName, "first-target")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(root.FullName, "second-target")).FullName;
            await PanelInitialLoadingTests.RunOnStaAsync(owner =>
            {
                string link = ShortcutWizard.CreateShortcut(entry, "target.lnk", first);
                Assert.Equal(first, NetworkShortcutNavigation.TryGetTarget(entry, root.FullName));
                File.Delete(link);
                Assert.Null(NetworkShortcutNavigation.TryGetTarget(entry, root.FullName));
                _ = ShortcutWizard.CreateShortcut(entry, "target.lnk", second);
                Assert.Equal(second, NetworkShortcutNavigation.TryGetTarget(entry, root.FullName));
                return Task.CompletedTask;
            });
        }
        finally
        {
            Assert.StartsWith(Path.GetTempPath(), root.FullName, StringComparison.OrdinalIgnoreCase);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task NativeNavigationRedirectsOnlyWhenSavedTargetMetadataCanBeRead()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.NetworkLocationCallback.");
        try
        {
            string entry = Directory.CreateDirectory(Path.Combine(root.FullName, "storage_sdb")).FullName;
            string target = Directory.CreateDirectory(Path.Combine(root.FullName, "target")).FullName;
            await PanelInitialLoadingTests.RunOnStaAsync(owner =>
            {
                string link = ShortcutWizard.CreateShortcut(entry, "target.lnk", target);
                int result = NativeMethods.SHParseDisplayName(entry, IntPtr.Zero, out IntPtr item, 0, out _);
                Assert.True(result >= 0);
                Assert.NotEqual(IntPtr.Zero, item);
                try
                {
                    using var host = new ExplorerHost(root.FullName);
                    const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                    typeof(ExplorerHost).GetField("_networkShortcutsPath", fields)!.SetValue(host, root.FullName);
                    typeof(ExplorerHost).GetField("_pendingNavigationPath", fields)!.SetValue(host, root.FullName);
                    var events = new ExplorerBrowserEventsImpl(host);
                    Assert.Equal(unchecked((int)0x80004004), events.OnNavigationPending(item));
                    Assert.Equal(root.FullName,
                        typeof(ExplorerHost).GetField("_pendingNavigationPath", fields)!.GetValue(host));
                    Assert.Equal(root.FullName, host.GetCurrentPath());
                    File.Delete(link);
                    Assert.Equal(0, events.OnNavigationPending(item));
                    Assert.Equal(entry,
                        typeof(ExplorerHost).GetField("_pendingNavigationPath", fields)!.GetValue(host));
                }
                finally { Marshal.FreeCoTaskMem(item); }
                return Task.CompletedTask;
            });
        }
        finally
        {
            Assert.StartsWith(Path.GetTempPath(), root.FullName, StringComparison.OrdinalIgnoreCase);
            root.Delete(recursive: true);
        }
    }
}
