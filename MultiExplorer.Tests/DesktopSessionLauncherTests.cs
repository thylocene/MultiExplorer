using System.Text.Json;
using System.Runtime.InteropServices;
using Xunit.Abstractions;

namespace MultiExplorer.Tests;

[Collection("MainForm startup")]
public sealed class DesktopSessionLauncherTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void HandoffOnlyOccursForAnElevatedLaunchAndCannotLoop(
        bool elevated, bool relaunched, bool expected)
    {
        string[] arguments = relaunched ? ["--startup", "--DESKTOP-SESSION"] : ["--startup"];
        Assert.Equal(expected, DesktopSessionLauncher.ShouldRelaunch(arguments, elevated));
    }

    [Fact]
    public async Task HandoffPreservesArgumentsAndReadsThisPcInTheDesktopSession()
    {
        DirectoryInfo root = Directory.CreateTempSubdirectory("MultiExplorer.DesktopSession.");
        try
        {
            string[] arguments = ["--this-pc-test", root.FullName, "folder with spaces", "", "a\"b", @"C:\trailing space\", "日本語"];
            string[] expectedNames = [];
            await PanelInitialLoadingTests.RunOnStaAsync(_ =>
            {
                expectedNames = ReadDesktopThisPcNames();
                Assert.True(DesktopSessionLauncher.TryStart(
                    Path.Combine(AppContext.BaseDirectory, "MultiExplorer.Tests.exe"), arguments,
                    0 /* SW_HIDE */));
                return Task.CompletedTask;
            });
            string resultPath = Path.Combine(root.FullName, "result.json");
            string failurePath = Path.Combine(root.FullName, "failure.txt");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!File.Exists(resultPath))
            {
                Assert.False(File.Exists(failurePath), File.Exists(failurePath)
                    ? await File.ReadAllTextAsync(failurePath, timeout.Token) : null);
                await Task.Delay(50, timeout.Token);
            }
            using JsonDocument result = JsonDocument.Parse(await File.ReadAllTextAsync(resultPath, timeout.Token));
            Assert.False(result.RootElement.GetProperty("Elevated").GetBoolean());
            Assert.Equal(arguments, result.RootElement.GetProperty("Arguments").EnumerateArray()
                .Select(value => value.GetString()).ToArray());
            string[] names = result.RootElement.GetProperty("Names").EnumerateArray()
                .Select(value => value.GetString()!).ToArray();
            Assert.Equal(expectedNames.Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
            int nativeCount = result.RootElement.GetProperty("NativeItemCount").GetInt32();
            Assert.True(nativeCount >= names.Length);
            output.WriteLine($"Desktop-session This PC: {string.Join(", ", names)}. Native items: {nativeCount}.");
            string[] paths = result.RootElement.GetProperty("Paths").EnumerateArray()
                .Select(value => value.GetString()!).ToArray();
            Assert.NotEmpty(paths);
            Assert.All(paths, path => Assert.True(Path.IsPathFullyQualified(path)));
            Assert.Contains(Path.GetPathRoot(Environment.SystemDirectory)!, paths,
                StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Assert.StartsWith(Path.GetTempPath(), root.FullName, StringComparison.OrdinalIgnoreCase);
            root.Delete(recursive: true);
        }
    }

    private static string[] ReadDesktopThisPcNames()
    {
        var objects = new List<object>();
        try
        {
            dynamic windows = Activator.CreateInstance(Type.GetTypeFromCLSID(
                new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), throwOnError: true)!)!;
            objects.Add(windows);
            object location = 0;
            object root = 0;
            int handle = 0;
            dynamic desktop = windows.FindWindowSW(ref location, ref root, 8, out handle, 1);
            objects.Add(desktop);
            dynamic document = desktop.Document;
            objects.Add(document);
            dynamic shell = document.Application;
            objects.Add(shell);
            dynamic folder = shell.NameSpace(17);
            objects.Add(folder);
            dynamic items = folder.Items();
            objects.Add(items);
            var names = new List<string>();
            for (int i = 0; i < (int)items.Count; i++)
            {
                dynamic item = items.Item(i);
                objects.Add(item);
                if ((bool)item.IsFolder && (bool)item.IsFileSystem) names.Add((string)item.Name);
            }
            return names.ToArray();
        }
        finally
        {
            foreach (object item in objects.AsEnumerable().Reverse())
                if (Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
        }
    }
}
